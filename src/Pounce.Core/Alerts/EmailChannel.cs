using System.Globalization;
using Amazon.CognitoIdentityProvider;
using Amazon.CognitoIdentityProvider.Model;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pounce.Core.Data;

namespace Pounce.Core.Alerts;

/// <summary>Where people's email addresses live. Pounce never stores them.</summary>
public interface IUserDirectory
{
    /// <returns>Null unless they have an address and it's verified.</returns>
    Task<string?> VerifiedEmailAsync(string loginId, CancellationToken cancellationToken);
}

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string text, CancellationToken cancellationToken);
}

/// <summary>What an alert says, in any channel.</summary>
public sealed record AlertMessage(string Title, string Text);

/// <summary>Sends one delivery by email, once, however many times SNS hands it over.</summary>
public sealed class EmailChannel(
    IPounceDatabase databases, IUserDirectory users, IEmailSender email, TimeProvider clock, IConfiguration configuration, ILogger<EmailChannel> logger)
{
    /// <summary>Throws if sending failed, so Lambda tries again and then keeps it in the dead-letter queue.</summary>
    public async Task SendAsync(Guid deliveryId, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var delivery = await database.NotificationDeliveries.SingleOrDefaultAsync(d => d.Id == deliveryId, cancellationToken);
        if (delivery is null || delivery.Status is DeliveryStatus.Sent or DeliveryStatus.Failed) return;

        var found = await (
            from alert in database.Alerts
            where alert.Id == delivery.AlertId && alert.OwnerId == delivery.OwnerId
            join user in database.Users on alert.OwnerId equals user.Id
            select new
            {
                alert,
                user.LoginId,
                Product = database.ProductWatches.Where(w => w.Id == alert.WatchId && w.OwnerId == alert.OwnerId).Select(w => w.Name).FirstOrDefault(),
                Shop = database.Listings.Where(l => l.Id == alert.ListingId).Select(l => l.Shop.Name).FirstOrDefault(),
            }).SingleOrDefaultAsync(cancellationToken);
        var to = found is null ? null : await users.VerifiedEmailAsync(found.LoginId, cancellationToken);
        if (found is null || to is null)
        {
            // Trying again wouldn't help. The alert is still in the tray.
            logger.LogWarning("Delivery {Delivery} can't be emailed, because {Reason}", deliveryId, found is null ? "its alert has gone" : "there's no verified address");
            delivery.Status = DeliveryStatus.Failed;
            await database.SaveChangesAsync(CancellationToken.None);
            return;
        }

        var otherShops = found.alert.Type == AlertType.ListingGone
            ? await ListingGoneRule.OtherShopsCheckedDailyAsync(database, found.alert, clock.GetUtcNow(), cancellationToken)
            : 0;
        var message = Describe(found.alert, found.Product ?? "A product", found.Shop ?? "a shop", otherShops);
        var link = $"{configuration["Website:Address"]?.TrimEnd('/')}/products/{found.alert.WatchId}";

        // Counted first, so a crash while sending still counts.
        delivery.Attempts++;
        await database.SaveChangesAsync(CancellationToken.None);
        await email.SendAsync(to, message.Title, $"{message.Text}{Environment.NewLine}{Environment.NewLine}See it in Pounce: {link}", cancellationToken);
        delivery.Status = DeliveryStatus.Sent;
        delivery.SentAt = clock.GetUtcNow();
        await database.SaveChangesAsync(CancellationToken.None);
    }

    /// <summary>The same words as the tray.</summary>
    public static AlertMessage Describe(Alert alert, string product, string shop, int otherShops) => alert.Type switch
    {
        AlertType.TargetPrice => new(
            $"{product} is down to {Money(alert.Price!.Value)}",
            $"{product} reached your target: {Money(alert.Price!.Value)} at {shop}{(alert.IncludesDelivery ? "" : ", delivery not included")}."),
        AlertType.ListingGone => new(
            $"{product} is no longer found at {shop}",
            $"Pounce can no longer find {product} at {shop}, so it now checks there weekly in case it comes back. " + otherShops switch
            {
                0 => "No other shops are being checked daily.",
                1 => "1 other shop is still checked daily.",
                _ => $"{otherShops} other shops are still checked daily.",
            }),
        _ => throw new ArgumentOutOfRangeException(nameof(alert), alert.Type, "Only a person's own alerts are sent."),
    };

    private static string Money(decimal amount) => amount.ToString("C", CultureInfo.GetCultureInfo("en-GB"));
}

public sealed class CognitoUserDirectory(IAmazonCognitoIdentityProvider cognito, string userPoolId) : IUserDirectory
{
    public async Task<string?> VerifiedEmailAsync(string loginId, CancellationToken cancellationToken)
    {
        try
        {
            // The pool signs in by email, so each person's username is their login ID.
            var user = await cognito.AdminGetUserAsync(new AdminGetUserRequest { UserPoolId = userPoolId, Username = loginId }, cancellationToken);
            string? Read(string name) => user.UserAttributes.FirstOrDefault(a => a.Name == name)?.Value;
            return Read("email_verified") == "true" ? Read("email") : null;
        }
        catch (UserNotFoundException)
        {
            return null;
        }
    }
}

public sealed class SesEmailSender(IAmazonSimpleEmailServiceV2 ses, string from) : IEmailSender
{
    public Task SendAsync(string to, string subject, string text, CancellationToken cancellationToken) =>
        ses.SendEmailAsync(new SendEmailRequest
        {
            FromEmailAddress = from,
            Destination = new Destination { ToAddresses = [to] },
            Content = new EmailContent
            {
                Simple = new Message
                {
                    Subject = new Content { Data = subject, Charset = "UTF-8" },
                    Body = new Body { Text = new Content { Data = text, Charset = "UTF-8" } },
                },
            },
        }, cancellationToken);
}

public static class EmailSetup
{
    /// <summary>Needs Login:UserPoolId and Email:From, which only a deployed email Lambda has.</summary>
    public static IServiceCollection AddEmailChannel(this IServiceCollection services, IConfiguration configuration) => services
        .AddSingleton<IUserDirectory>(_ => new CognitoUserDirectory(new AmazonCognitoIdentityProviderClient(), Required(configuration, "Login:UserPoolId")))
        .AddSingleton<IEmailSender>(_ => new SesEmailSender(new AmazonSimpleEmailServiceV2Client(), Required(configuration, "Email:From")))
        .AddScoped<EmailChannel>();

    private static string Required(IConfiguration configuration, string key) =>
        configuration[key] is { Length: > 0 } value ? value : throw new InvalidOperationException($"Set {key}");
}
