using Amazon.CDK;
using Amazon.CDK.AWS.Budgets;
using Amazon.CDK.AWS.Cognito;
using Amazon.CDK.AWS.DSQL;
using Amazon.CDK.AWS.KMS;
using Amazon.CDK.AWS.SES;
using Constructs;

namespace Pounce.Infrastructure;

/// <summary>Everything that would lose data if it were replaced.</summary>
public sealed class DataStack : Stack
{
    public CfnCluster Database { get; }
    public UserPool Users { get; }

    /// <summary>Where Cognito's own sign-in pages are.</summary>
    public UserPoolDomain SignInAddress { get; }

    /// <summary>Alerts are emailed from this domain. Replacing it would need new DNS records.</summary>
    public EmailIdentity EmailDomain { get; }

    /// <summary>Where people open Pounce. Its DNS records and certificate are set up by hand.</summary>
    public string WebsiteDomain { get; }

    /// <summary>Encrypts Discord webhook addresses. Losing it would lose every connection, so it's kept.</summary>
    public Key WebhookKey { get; }

    /// <summary>Nobody reads replies, so this address needs no mailbox.</summary>
    public string EmailFrom { get; }

    public DataStack(Construct scope, string id, IStackProps props) : base(scope, id, props)
    {
        Database = new CfnCluster(this, "Database", new CfnClusterProps { DeletionProtectionEnabled = true });
        Database.ApplyRemovalPolicy(RemovalPolicy.RETAIN);

        WebsiteDomain = (string)Node.GetContext("websiteDomain");
        Users = new UserPool(this, "Users", new UserPoolProps
        {
            UserPoolName = "Pounce",
            // The newer sign-in pages need this plan. It's free for up to 10,000 people a month.
            FeaturePlan = FeaturePlan.ESSENTIALS,
            SelfSignUpEnabled = false,
            UserInvitation = new UserInvitationConfig
            {
                EmailSubject = "Your Pounce account is ready",
                EmailBody = InvitationEmail($"https://{WebsiteDomain}"),
            },
            SignInAliases = new SignInAliases { Email = true },
            SignInCaseSensitive = false,
            AccountRecovery = AccountRecovery.EMAIL_ONLY,
            PasswordPolicy = new PasswordPolicy { MinLength = 12 },
            // Owners must use two-step login. Cognito can only require it for everyone or no one.
            Mfa = Mfa.REQUIRED,
            MfaSecondFactor = new MfaSecondFactor { Otp = true, Sms = false },
            DeletionProtection = true,
            RemovalPolicy = RemovalPolicy.RETAIN,
        });
        SignInAddress = Users.AddDomain("SignIn", new UserPoolDomainOptions
        {
            CognitoDomain = new CognitoDomainOptions { DomainPrefix = $"pounce-{Account}" },
            ManagedLoginVersion = ManagedLoginVersion.NEWER_MANAGED_LOGIN,
        });
        foreach (var role in new[] { "Owner", "Admin", "Member" })
            Users.AddGroup(role, new UserPoolGroupOptions { GroupName = role });

        AddSpendingAlert();

        // About $1 a month. Rotation is off, because each rotation adds to that and the webhooks can be replaced by reconnecting.
        WebhookKey = new Key(this, "WebhookKey", new KeyProps
        {
            Description = "Pounce: encrypts Discord webhook addresses",
            RemovalPolicy = RemovalPolicy.RETAIN,
            PendingWindow = Duration.Days(30),
        });

        // SES checks the domain through these DNS records, which the Owner adds where its DNS is. Signing mail with the
        // domain's own key means it passes the domain's anti-spoofing checks.
        var domain = (string)Node.GetContext("emailDomain");
        EmailFrom = $"Pounce <alerts@{domain}>";
        EmailDomain = new EmailIdentity(this, "EmailDomain", new EmailIdentityProps { Identity = Identity.Domain(domain) });
        var records = EmailDomain.DkimRecords;
        for (var i = 0; i < records.Length; i++)
        {
            _ = new CfnOutput(this, $"EmailDnsRecord{i + 1}", new CfnOutputProps
            {
                Value = $"CNAME {records[i].Name} -> {records[i].Value}",
                Description = "Add this to the email domain's DNS",
            });
        }

        _ = new CfnOutput(this, "UserPoolId", new CfnOutputProps { Value = Users.UserPoolId, Description = "Used by deploy/add-user.ps1" });
    }

    /// <summary>Cognito replaces {username} and {####}, the temporary password.</summary>
    private static string InvitationEmail(string websiteAddress)
    {
        return "<p>You can now use Pounce to watch product prices.</p>"
            + $"<p>Sign in at <a href=\"{websiteAddress}\">{websiteAddress}</a></p>"
            + "<p>Email address: {username}</p>"
            + "<p>Temporary password, which lasts 7 days:</p>"
            + "<pre style=\"font-size: 18px\">{####}</pre>"
            + "<p>When you sign in, you'll choose your own password and set up an authenticator app.</p>";
    }

    /// <summary>
    /// Warns about the whole AWS account's bill. It's in this stack because this one is deployed first.
    /// It only sends emails. It doesn't stop any spending.
    /// </summary>
    private void AddSpendingAlert()
    {
        // Not in the repository, because it's personal. AWS remembers it after the first deployment.
        var email = new CfnParameter(this, "AlertEmail", new CfnParameterProps
        {
            Description = "Where to send AWS spending alerts",
            AllowedPattern = @"[^@\s]+@[^@\s]+\.[^@\s]+",
        });
        _ = new CfnBudget(this, "MonthlySpending", new CfnBudgetProps
        {
            Budget = new CfnBudget.BudgetDataProperty
            {
                BudgetType = "COST",
                TimeUnit = "MONTHLY",
                BudgetLimit = new CfnBudget.SpendProperty { Amount = 20, Unit = "USD" },
            },
            NotificationsWithSubscribers = new[] { 50, 80, 100 }.Select(percent => new CfnBudget.NotificationWithSubscribersProperty
            {
                Notification = new CfnBudget.NotificationProperty
                {
                    NotificationType = "ACTUAL",
                    ComparisonOperator = "GREATER_THAN",
                    Threshold = percent,
                    ThresholdType = "PERCENTAGE",
                },
                Subscribers = new[] { new CfnBudget.SubscriberProperty { SubscriptionType = "EMAIL", Address = email.ValueAsString } },
            }).ToArray(),
        });
    }
}
