using Amazon.CognitoIdentityProvider;
using Amazon.CognitoIdentityProvider.Model;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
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

/// <summary>Emails their verified sign-in address.</summary>
public sealed class EmailChannel(IUserDirectory users, IEmailSender email) : IAlertChannel
{
    public ChannelType Type => ChannelType.Email;

    public async Task<bool> SendAsync(Recipient to, AlertMessage message, CancellationToken cancellationToken)
    {
        if (await users.VerifiedEmailAsync(to.LoginId, cancellationToken) is not { } address) return false;
        await email.SendAsync(address, message.Title, $"{message.Text}{Environment.NewLine}{Environment.NewLine}See it in Pounce: {message.Link}", cancellationToken);
        return true;
    }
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
