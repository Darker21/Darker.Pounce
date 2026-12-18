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

    public DataStack(Construct scope, string id, IStackProps props) : base(scope, id, props)
    {
        Database = new CfnCluster(this, "Database", new CfnClusterProps { DeletionProtectionEnabled = true });
        Database.ApplyRemovalPolicy(RemovalPolicy.RETAIN);

        Users = new UserPool(this, "Users", new UserPoolProps
        {
            SelfSignUpEnabled = false,
            SignInAliases = new SignInAliases { Email = true },
            SignInCaseSensitive = false,
            AccountRecovery = AccountRecovery.EMAIL_ONLY,
            PasswordPolicy = new PasswordPolicy { MinLength = 12 },
            // Optional here because members may skip it. The login task makes it required for Owners.
            Mfa = Mfa.OPTIONAL,
            MfaSecondFactor = new MfaSecondFactor { Otp = true, Sms = false },
            DeletionProtection = true,
            RemovalPolicy = RemovalPolicy.RETAIN,
        });
        Users.AddDomain("SignIn", new UserPoolDomainOptions
        {
            CognitoDomain = new CognitoDomainOptions { DomainPrefix = $"pounce-{Account}" },
        });
        foreach (var role in new[] { "Owner", "Admin", "Member" })
            Users.AddGroup(role, new UserPoolGroupOptions { GroupName = role });

        AddSpendingAlert();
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
