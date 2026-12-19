using Amazon.CDK;
using Amazon.CDK.AWS.Budgets;
using Amazon.CDK.AWS.Cognito;
using Amazon.CDK.AWS.DSQL;
using Constructs;

namespace Pounce.Infrastructure;

/// <summary>Everything that would lose data if it were replaced.</summary>
public sealed class DataStack : Stack
{
    public CfnCluster Database { get; }
    public UserPool Users { get; }

    /// <summary>Where Cognito's own sign-in pages are.</summary>
    public UserPoolDomain SignInAddress { get; }

    public DataStack(Construct scope, string id, IStackProps props) : base(scope, id, props)
    {
        Database = new CfnCluster(this, "Database", new CfnClusterProps { DeletionProtectionEnabled = true });
        Database.ApplyRemovalPolicy(RemovalPolicy.RETAIN);

        Users = new UserPool(this, "Users", new UserPoolProps
        {
            UserPoolName = "Pounce",
            // The newer sign-in pages need this plan. It's free for up to 10,000 people a month.
            FeaturePlan = FeaturePlan.ESSENTIALS,
            SelfSignUpEnabled = false,
            UserInvitation = new UserInvitationConfig
            {
                EmailSubject = "Your Pounce account is ready",
                EmailBody = InvitationEmail(Node.TryGetContext("websiteAddress") as string),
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

        _ = new CfnOutput(this, "UserPoolId", new CfnOutputProps { Value = Users.UserPoolId, Description = "Used by deploy/add-user.ps1" });
    }

    /// <summary>Cognito replaces {username} and {####}, the temporary password.</summary>
    private static string InvitationEmail(string? websiteAddress)
    {
        // The website is created after this stack, so a brand new AWS account has no address to link to yet.
        var link = websiteAddress is null ? "" : $"<p>Sign in at <a href=\"{websiteAddress}\">{websiteAddress}</a></p>";
        return "<p>You can now use Pounce to watch product prices.</p>"
            + link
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
