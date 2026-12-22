using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Pounce.Core.Data;

namespace Pounce.Core.Alerts;

/// <summary>What an alert says, in any channel.</summary>
/// <param name="Link">Opens the product in Pounce.</param>
public sealed record AlertMessage(string Title, string Text, string Link);

/// <summary>Who a delivery is for, and where it goes.</summary>
public sealed record Recipient(string LoginId, NotificationDestination Destination);

/// <summary>One way of sending alerts, such as email or Discord.</summary>
public interface IAlertChannel
{
    ChannelType Type { get; }

    /// <returns>False if it can never be sent, so trying again wouldn't help.</returns>
    /// <exception cref="Exception">If it might work next time.</exception>
    Task<bool> SendAsync(Recipient to, AlertMessage message, CancellationToken cancellationToken);
}

/// <summary>Sends one delivery through its channel, once, however many times SNS hands it over.</summary>
public sealed class AlertSender(
    IPounceDatabase databases, IEnumerable<IAlertChannel> channels, TimeProvider clock, IConfiguration configuration, ILogger<AlertSender> logger)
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
            join destination in database.NotificationDestinations on delivery.DestinationId equals destination.Id
            where destination.OwnerId == delivery.OwnerId
            select new
            {
                alert,
                user.LoginId,
                destination,
                Product = database.ProductWatches.Where(w => w.Id == alert.WatchId && w.OwnerId == alert.OwnerId).Select(w => w.Name).FirstOrDefault(),
                Shop = database.Listings.Where(l => l.Id == alert.ListingId).Select(l => l.Shop.Name).FirstOrDefault(),
            }).SingleOrDefaultAsync(cancellationToken);
        if (found is null || !found.destination.Enabled)
        {
            await GiveUpAsync(database, delivery, found is null ? "its alert or destination has gone" : "its destination is turned off");
            return;
        }

        var otherShops = found.alert.Type == AlertType.ListingGone
            ? await ListingGoneRule.OtherShopsCheckedDailyAsync(database, found.alert, clock.GetUtcNow(), cancellationToken)
            : 0;
        var message = Describe(found.alert, found.Product ?? "A product", found.Shop ?? "a shop", otherShops,
            $"{configuration["Website:Address"]?.TrimEnd('/')}/products/{found.alert.WatchId}");
        var channel = channels.Single(c => c.Type == found.destination.Type);

        // Counted first, so a crash while sending still counts.
        delivery.Attempts++;
        await database.SaveChangesAsync(CancellationToken.None);
        if (!await channel.SendAsync(new Recipient(found.LoginId, found.destination), message, cancellationToken))
        {
            await GiveUpAsync(database, delivery, "its channel refused it");
            return;
        }
        delivery.Status = DeliveryStatus.Sent;
        delivery.SentAt = clock.GetUtcNow();
        await database.SaveChangesAsync(CancellationToken.None);
    }

    /// <summary>Sends a fixed message, so people can see where alerts will arrive. Nothing is saved.</summary>
    /// <exception cref="Exception">If it might work next time, so Lambda tries again.</exception>
    public async Task SendTestAsync(Guid destinationId, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var found = await (
            from destination in database.NotificationDestinations
            where destination.Id == destinationId && destination.Enabled
            join user in database.Users on destination.OwnerId equals user.Id
            select new { destination, user.LoginId }).SingleOrDefaultAsync(cancellationToken);
        if (found is null) return;
        var message = new AlertMessage(
            "Test alert from Pounce",
            "This is a test. When one of your watches reaches its target price, Pounce will send the alert here.",
            $"{configuration["Website:Address"]?.TrimEnd('/')}/alerts");
        var channel = channels.Single(c => c.Type == found.destination.Type);
        if (!await channel.SendAsync(new Recipient(found.LoginId, found.destination), message, cancellationToken))
            logger.LogWarning("Test for destination {Destination} can't be sent", destinationId);
    }

    /// <summary>Trying again wouldn't help. The alert is still in the tray.</summary>
    private async Task GiveUpAsync(PounceContext database, NotificationDelivery delivery, string reason)
    {
        logger.LogWarning("Delivery {Delivery} can't be sent, because {Reason}", delivery.Id, reason);
        delivery.Status = DeliveryStatus.Failed;
        await database.SaveChangesAsync(CancellationToken.None);
    }

    /// <summary>The same words as the tray.</summary>
    public static AlertMessage Describe(Alert alert, string product, string shop, int otherShops, string link) => alert.Type switch
    {
        AlertType.TargetPrice => new(
            $"{product} is down to {Money(alert.Price!.Value)}",
            $"{product} reached your target: {Money(alert.Price!.Value)} at {shop}{(alert.IncludesDelivery ? "" : ", delivery not included")}.",
            link),
        AlertType.ListingGone => new(
            $"{product} is no longer found at {shop}",
            $"Pounce can no longer find {product} at {shop}, so it now checks there weekly in case it comes back. " + otherShops switch
            {
                0 => "No other shops are being checked daily.",
                1 => "1 other shop is still checked daily.",
                _ => $"{otherShops} other shops are still checked daily.",
            },
            link),
        AlertType.ProductFailing => new(
            $"Pounce can’t get a price for {product} at {shop}",
            $"Pounce hasn’t been able to get a price for {product} at {shop} for a few days. It may no longer be sold new, or it may be the wrong product. "
                + "If it’s wrong, stop watching it and add the right one.",
            link),
        _ => throw new ArgumentOutOfRangeException(nameof(alert), alert.Type, "Only a person's own alerts are sent."),
    };

    private static string Money(decimal amount) => amount.ToString("C", CultureInfo.GetCultureInfo("en-GB"));
}
