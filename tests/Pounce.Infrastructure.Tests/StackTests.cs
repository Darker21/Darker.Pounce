using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.CDK;
using Amazon.CDK.Assertions;

namespace Pounce.Infrastructure.Tests;

/// <summary>Builds both stacks once, without contacting AWS. Needs Node.js, which CDK uses.</summary>
public sealed class Stacks : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("pounce-stacks").FullName;

    public Template Data { get; }
    public Template App { get; }

    public Stacks()
    {
        Publish(_folder, "<script type=\"importmap\">{\r\n}</script>");
        var app = Stacks.NewApp();
        var environment = new Amazon.CDK.Environment { Account = "111111111111", Region = "eu-west-2" };
        var data = new DataStack(app, "Data", new StackProps { Env = environment });
        var site = new AppStack(app, "App", new AppStackProps { Env = environment, Data = data, PublishFolder = _folder });
        PounceTags.AddTo(app);
        Data = Template.FromStack(data);
        App = Template.FromStack(site);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>With the settings cdk.json gives a real deployment.</summary>
    public static App NewApp()
    {
        var app = new App();
        app.Node.SetContext("emailDomain", "example.com");
        app.Node.SetContext("websiteDomain", "pounce.example");
        app.Node.SetContext("certificateId", "made-up");
        return app;
    }

    /// <summary>Stands in for the published files the stacks include.</summary>
    public static void Publish(string to, string page)
    {
        foreach (var folder in new[] { "api", "price-checker", "database-setup", "web/wwwroot" })
        {
            var path = Directory.CreateDirectory(Path.Combine(to, folder)).FullName;
            File.WriteAllText(Path.Combine(path, "placeholder.txt"), folder);
        }
        File.WriteAllText(Path.Combine(to, "web/wwwroot", "index.html"), page);
    }

    /// <summary>The properties of every resource of one type.</summary>
    public static List<JsonNode> Find(Template template, string type) =>
        JsonSerializer.SerializeToNode(template.ToJSON())!["Resources"]!.AsObject()
            .Where(r => (string?)r.Value!["Type"] == type).Select(r => r.Value!["Properties"]!).ToList();
}

public class StackTests(Stacks stacks) : IClassFixture<Stacks>
{
    [Fact]
    public void Page_that_the_security_policy_cannot_cover_is_not_deployed()
    {
        var folder = Directory.CreateTempSubdirectory("pounce-stacks").FullName;
        try
        {
            Stacks.Publish(folder, "<p>No import map</p>");
            var app = Stacks.NewApp();
            var environment = new Amazon.CDK.Environment { Account = "111111111111", Region = "eu-west-2" };
            var data = new DataStack(app, "Data", new StackProps { Env = environment });

            var problem = Assert.Throws<InvalidOperationException>(() =>
                new AppStack(app, "App", new AppStackProps { Env = environment, Data = data, PublishFolder = folder }));

            Assert.Contains("import map", problem.Message);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void People_cannot_sign_themselves_up()
    {
        var pool = Assert.Single(Stacks.Find(stacks.Data, "AWS::Cognito::UserPool"));
        Assert.True((bool)pool["AdminCreateUserConfig"]!["AllowAdminCreateUserOnly"]!);
    }

    [Fact]
    public void Invitation_email_links_to_the_website_and_keeps_the_password_apart()
    {
        var pool = Assert.Single(Stacks.Find(stacks.Data, "AWS::Cognito::UserPool"));
        var email = (string)pool["AdminCreateUserConfig"]!["InviteMessageTemplate"]!["EmailMessage"]!;

        Assert.Contains("<a href=\"https://pounce.example\">https://pounce.example</a>", email);
        Assert.Contains("{username}", email);
        // Punctuation next to the password looks like part of it.
        Assert.Contains(">{####}</pre>", email);
    }

    [Fact]
    public void Site_and_sign_in_use_the_domain_name()
    {
        var site = Assert.Single(Stacks.Find(stacks.App, "AWS::CloudFront::Distribution"))["DistributionConfig"]!;
        Assert.Equal("pounce.example", (string?)Assert.Single(site["Aliases"]!.AsArray()));
        // CloudFront refuses certificates from anywhere but Virginia.
        Assert.Contains("acm:us-east-1:111111111111:certificate/made-up", site["ViewerCertificate"]!["AcmCertificateArn"]!.ToJsonString());

        var signIn = Assert.Single(Stacks.Find(stacks.App, "AWS::Cognito::UserPoolClient"));
        Assert.Equal("https://pounce.example/authentication/login-callback", (string?)Assert.Single(signIn["CallbackURLs"]!.AsArray()));
        Assert.Equal("https://pounce.example/authentication/logged-out", (string?)Assert.Single(signIn["LogoutURLs"]!.AsArray()));
    }

    [Fact]
    public void Site_only_answers_visitors_in_the_uk()
    {
        var site = Assert.Single(Stacks.Find(stacks.App, "AWS::CloudFront::Distribution"))["DistributionConfig"]!;
        var limit = site["Restrictions"]!["GeoRestriction"]!;

        Assert.Equal("whitelist", (string?)limit["RestrictionType"]);
        Assert.Equal("GB", (string?)Assert.Single(limit["Locations"]!.AsArray()));
    }

    [Fact]
    public void Links_to_the_old_address_go_to_the_domain_name()
    {
        var code = (string)Assert.Single(Stacks.Find(stacks.App, "AWS::CloudFront::Function"))["FunctionCode"]!;

        Assert.Contains("request.headers.host.value !== 'pounce.example'", code);
        Assert.Contains("'https://pounce.example' + request.uri", code);
    }

    [Fact]
    public void There_is_a_group_for_each_role()
    {
        var groups = Stacks.Find(stacks.Data, "AWS::Cognito::UserPoolGroup").Select(g => (string?)g["GroupName"]);
        Assert.Equal(["Admin", "Member", "Owner"], groups.Order());
    }

    [Fact]
    public void Everyone_needs_an_authenticator_app()
    {
        // Cognito can't require this for Owners alone.
        var pool = Assert.Single(Stacks.Find(stacks.Data, "AWS::Cognito::UserPool"));
        Assert.Equal("ON", (string?)pool["MfaConfiguration"]);
        Assert.Equal(["SOFTWARE_TOKEN_MFA"], pool["EnabledMfas"]!.AsArray().Select(m => (string?)m));
    }

    [Fact]
    public void Sign_in_pages_have_the_style_they_need()
    {
        Assert.Equal(2, (int)Assert.Single(Stacks.Find(stacks.Data, "AWS::Cognito::UserPoolDomain"))["ManagedLoginVersion"]!);
        Assert.Single(Stacks.Find(stacks.App, "AWS::Cognito::ManagedLoginBranding"));
    }

    [Fact]
    public void Website_sign_in_uses_codes_and_has_no_secret()
    {
        var client = Assert.Single(Stacks.Find(stacks.App, "AWS::Cognito::UserPoolClient"));
        Assert.Equal(["code"], client["AllowedOAuthFlows"]!.AsArray().Select(f => (string?)f));
        Assert.False((bool)client["GenerateSecret"]!);
    }

    [Fact]
    public void Api_is_told_which_login_provider_to_trust()
    {
        var api = Stacks.Find(stacks.App, "AWS::Lambda::Function").Single(f => (string?)f["Handler"] == "Pounce.Api");
        Assert.NotNull(api["Environment"]!["Variables"]!["Login__Authority"]);
        Assert.NotNull(api["Environment"]!["Variables"]!["Login__ClientId"]);
    }

    [Fact]
    public void Api_has_more_processing_power_than_work_nobody_waits_for()
    {
        int Memory(string handler) => (int)Stacks.Find(stacks.App, "AWS::Lambda::Function").Where(f => (string?)f["Handler"] == handler).Max(f => (int)f["MemorySize"]!);

        Assert.Equal((1024, 512, 512), (Memory("Pounce.Api"), Memory("Pounce.PriceChecker"), Memory("Pounce.DatabaseSetup")));
    }

    [Fact]
    public void Pages_may_only_run_our_own_scripts()
    {
        var policy = Assert.Single(Stacks.Find(stacks.App, "AWS::CloudFront::ResponseHeadersPolicy"))
            ["ResponseHeadersPolicyConfig"]!["SecurityHeadersConfig"]!["ContentSecurityPolicy"]!["ContentSecurityPolicy"]!.ToJsonString(Readable);
        var scripts = policy.Split(';').Single(p => p.Contains("script-src"));
        // Browsers read Windows line endings as plain ones, so the fingerprint must too.
        var fingerprint = Convert.ToBase64String(SHA256.HashData("{\n}"u8));
        Assert.Equal($" script-src 'self' 'wasm-unsafe-eval' 'sha256-{fingerprint}'", scripts);
    }

    private static readonly JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Fact]
    public void Database_and_accounts_are_protected_from_deletion()
    {
        Assert.True((bool)Assert.Single(Stacks.Find(stacks.Data, "AWS::DSQL::Cluster"))["DeletionProtectionEnabled"]!);
        Assert.Equal("ACTIVE", (string?)Assert.Single(Stacks.Find(stacks.Data, "AWS::Cognito::UserPool"))["DeletionProtection"]);
    }

    [Fact]
    public void Only_the_health_check_works_without_signing_in()
    {
        var open = Stacks.Find(stacks.App, "AWS::ApiGatewayV2::Route").Where(r => (string?)r["AuthorizationType"] != "JWT");
        Assert.Equal("GET /api/health", (string?)Assert.Single(open)["RouteKey"]);
    }

    [Fact]
    public void Website_files_are_private()
    {
        var block = Assert.Single(Stacks.Find(stacks.App, "AWS::S3::Bucket"))["PublicAccessBlockConfiguration"]!.AsObject();
        Assert.Equal(4, block.Count);
        Assert.All(block, setting => Assert.True((bool)setting.Value!));
    }

    [Fact]
    public void Only_the_database_setup_can_change_tables()
    {
        var access = Stacks.Find(stacks.App, "AWS::IAM::Policy").ToDictionary(
            policy => (string)policy["Roles"]![0]!["Ref"]!,
            policy => policy["PolicyDocument"]!["Statement"]!.AsArray()
                .SelectMany(s => s!["Action"] is JsonArray several ? several.Select(a => (string)a!) : [(string)s["Action"]!])
                .Where(action => action.StartsWith("dsql:") || action == "*").ToList())
            .Where(role => role.Value.Count > 0).ToList();

        Assert.Equal(5, access.Count);
        Assert.All(access, role => Assert.Equal([role.Key.StartsWith("DatabaseSetup") ? "dsql:DbConnectAdmin" : "dsql:DbConnect"], role.Value));
    }

    [Fact]
    public void Tables_are_updated_before_new_app_code_starts()
    {
        var resources = JsonSerializer.SerializeToNode(stacks.App.ToJSON())!["Resources"]!.AsObject();
        var trigger = Assert.Single(resources, r => (string?)r.Value!["Type"] == "Custom::Trigger");
        var functions = resources.Where(r => (string?)r.Value!["Type"] == "AWS::Lambda::Function").ToList();

        var app = functions.Where(f => (string?)f.Value!["Properties"]!["Handler"] is "Pounce.Api" or "Pounce.PriceChecker").ToList();
        Assert.Equal(4, app.Count);
        Assert.All(app, function => Assert.Contains(trigger.Key, function.Value!["DependsOn"]!.AsArray().Select(d => (string?)d)));

        // Both must be linked to the database user, or the app couldn't sign in.
        var setup = functions.Single(f => (string?)f.Value!["Properties"]!["Handler"] == "Pounce.DatabaseSetup").Value!["Properties"]!;
        var settings = setup["Environment"]!["Variables"]!;
        Assert.Equal("admin", (string?)settings["Database__User"]);
        Assert.Contains("ApiServiceRole", settings["Database__AwsRoles"]!.ToJsonString());
        Assert.Contains("PriceCheckerServiceRole", settings["Database__AwsRoles"]!.ToJsonString());
        Assert.Contains("EmailServiceRole", settings["Database__AwsRoles"]!.ToJsonString());
        Assert.Contains("DiscordServiceRole", settings["Database__AwsRoles"]!.ToJsonString());
        // Giving up before it has finished could start it twice.
        Assert.True(int.Parse((string)trigger.Value!["Properties"]!["Timeout"]!) > 1000 * (int)setup["Timeout"]!);
    }

    [Fact]
    public void Everything_that_can_be_tagged_has_a_name_and_a_purpose()
    {
        // Found by type rather than by looking for tags, so a resource that loses its tags is noticed.
        string[] taggable = ["AWS::DSQL::Cluster", "AWS::Cognito::UserPool", "AWS::Budgets::Budget", "AWS::Logs::LogGroup", "AWS::IAM::Role",
            "AWS::Lambda::Function", "AWS::ApiGatewayV2::Api", "AWS::ApiGatewayV2::Stage", "AWS::S3::Bucket", "AWS::CloudFront::Distribution", "AWS::CloudFront::Function"];
        var names = new List<string>();
        foreach (var type in taggable)
        {
            var found = Stacks.Find(stacks.Data, type).Concat(Stacks.Find(stacks.App, type)).ToList();
            Assert.NotEmpty(found);
            foreach (var resource in found)
            {
                var tags = TagsOf(resource);
                names.Add(tags["Name"]);
                // CloudFormation copies this one from the stack to the only two resources CDK can't tag itself.
                if (!tags["Name"].Contains("TriggerCustomResourceProvider")) Assert.Equal("pounce", tags["purpose"]);
            }
        }

        Assert.Contains("Data/Database", names);
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.All(names, name => Assert.Matches(@"^[\w .:/=+@-]{1,256}$", name));
    }

    /// <summary>AWS uses a list for some types and a plain object for others.</summary>
    private static Dictionary<string, string> TagsOf(JsonNode resource) =>
        (resource["Tags"] ?? resource["UserPoolTags"] ?? resource["ResourceTags"]) switch
        {
            JsonArray list => list.ToDictionary(tag => (string)tag!["Key"]!, tag => (string)tag!["Value"]!),
            JsonObject map => map.ToDictionary(tag => tag.Key, tag => (string)tag.Value!),
            _ => [],
        };

    [Fact]
    public void Only_the_api_and_price_checker_can_read_the_canopy_key()
    {
        var readers = Stacks.Find(stacks.App, "AWS::IAM::Policy").Where(policy => policy.ToJsonString().Contains("\"ssm:")).ToList();

        Assert.Equal(["Api", "PriceChecker"], readers.Select(reader => ((string)reader["Roles"]![0]!["Ref"]!).Split("ServiceRole")[0]).Order());
        Assert.All(readers, reader => Assert.Contains(":parameter/pounce/canopy-api-key\"", reader.ToJsonString()));
        Assert.All(readers, reader => Assert.DoesNotContain("ssm:*", reader.ToJsonString()));
    }

    [Fact]
    public void Only_the_price_checker_and_api_publish_alerts_and_only_over_https()
    {
        var topic = JsonSerializer.SerializeToNode(stacks.App.ToJSON())!["Resources"]!.AsObject().Single(r => (string?)r.Value!["Type"] == "AWS::SNS::Topic").Key;
        var publishers = Stacks.Find(stacks.App, "AWS::IAM::Policy").Where(policy => policy.ToJsonString().Contains("\"sns:")).ToList();

        Assert.Equal(["Api", "PriceChecker"], publishers.Select(p => ((string)p["Roles"]![0]!["Ref"]!).Split("ServiceRole")[0]).Order());
        Assert.All(publishers, p => Assert.Contains($"{{\"Ref\":\"{topic}\"}}", p.ToJsonString()));
        foreach (var handler in new[] { "Pounce.PriceChecker", "Pounce.Api" })
        {
            var function = Stacks.Find(stacks.App, "AWS::Lambda::Function").Single(f => (string?)f["Handler"] == handler && f["DeadLetterConfig"] is null);
            Assert.Equal(topic, (string?)function["Environment"]!["Variables"]!["Alerts__TopicArn"]!["Ref"]);
        }
        var https = Assert.Single(Stacks.Find(stacks.App, "AWS::SNS::TopicPolicy")).ToJsonString();
        Assert.Contains("\"aws:SecureTransport\":\"false\"", https);
    }

    [Theory]
    [InlineData("Email")]
    [InlineData("Discord")]
    public void Each_channel_gets_only_its_own_alerts_and_keeps_failures(string channel)
    {
        var resources = JsonSerializer.SerializeToNode(stacks.App.ToJSON())!["Resources"]!.AsObject();
        var function = Assert.Single(resources, r => r.Key.StartsWith(channel) && (string?)r.Value!["Type"] == "AWS::Lambda::Function");
        Assert.Equal(channel, (string?)function.Value!["Properties"]!["Environment"]!["Variables"]!["Channel"]);

        var subscription = Assert.Single(Stacks.Find(stacks.App, "AWS::SNS::Subscription"), s => s["Endpoint"]!.ToJsonString().Contains(function.Key));
        Assert.Equal(("lambda", $"{{\"channel\":[\"{channel}\"]}}"), ((string?)subscription["Protocol"], subscription["FilterPolicy"]!.ToJsonString()));

        var queue = Assert.Single(resources, r => r.Key.StartsWith($"{channel}DeadLetters") && (string?)r.Value!["Type"] == "AWS::SQS::Queue");
        Assert.Equal(queue.Key, (string?)function.Value!["Properties"]!["DeadLetterConfig"]!["TargetArn"]!["Fn::GetAtt"]![0]);
        Assert.Equal(14 * 24 * 60 * 60, (int)queue.Value!["Properties"]!["MessageRetentionPeriod"]!);
        Assert.DoesNotContain("ssm:", Allowed($"{channel}ServiceRole"));
    }

    [Fact]
    public void Email_is_sent_from_the_domain_to_cognito_addresses()
    {
        var settings = Stacks.Find(stacks.App, "AWS::Lambda::Function").Single(f => (string?)f["Environment"]?["Variables"]?["Channel"] == "Email")["Environment"]!["Variables"]!;
        Assert.Equal("Pounce <alerts@example.com>", (string?)settings["Email__From"]);
        var allowed = Allowed("EmailServiceRole");
        Assert.Contains("ses:SendEmail", allowed);
        Assert.Contains("cognito-idp:AdminGetUser", allowed);
        Assert.DoesNotContain("kms:", allowed);
        Assert.Equal("example.com", (string?)Assert.Single(Stacks.Find(stacks.Data, "AWS::SES::EmailIdentity"))["EmailIdentity"]);
    }

    [Fact]
    public void Only_the_api_encrypts_webhooks_and_the_key_is_kept()
    {
        var key = JsonSerializer.SerializeToNode(stacks.Data.ToJSON())!["Resources"]!.AsObject().Single(r => (string?)r.Value!["Type"] == "AWS::KMS::Key").Value!;
        Assert.Equal("Retain", (string?)key["DeletionPolicy"]);

        Assert.Contains("kms:Encrypt", Allowed("ApiServiceRole"));
        Assert.DoesNotContain("kms:Decrypt", Allowed("ApiServiceRole"));
        Assert.Contains("ssm:GetParameter", Allowed("ApiServiceRole"));
        Assert.Contains("parameter/pounce/discord-client-secret", Allowed("ApiServiceRole"));
        foreach (var reader in new[] { "DiscordServiceRole", "PriceCheckerServiceRole" })
        {
            Assert.Contains("kms:Decrypt", Allowed(reader));
            Assert.DoesNotContain("kms:Encrypt", Allowed(reader));
        }
        var api = Stacks.Find(stacks.App, "AWS::Lambda::Function").Single(f => (string?)f["Handler"] == "Pounce.Api")["Environment"]!["Variables"]!;
        Assert.Equal("/pounce/discord-client-secret", (string?)api["Discord__ClientSecretParameter"]);
        Assert.Equal("https://pounce.example/alerts/discord", (string?)api["Discord__RedirectAddress"]);
    }

    private string Allowed(string rolePrefix) =>
        string.Join(" ", Stacks.Find(stacks.App, "AWS::IAM::Policy").Where(p => ((string)p["Roles"]![0]!["Ref"]!).StartsWith(rolePrefix)).Select(p => p.ToJsonString()));

    [Fact]
    public void Prices_are_checked_every_hour()
    {
        var schedule = Assert.Single(Stacks.Find(stacks.App, "AWS::Scheduler::Schedule"));
        Assert.Equal("rate(1 hour)", (string?)schedule["ScheduleExpression"]);
        // A missed round is picked up by the next one.
        Assert.Equal(0, (int)schedule["Target"]!["RetryPolicy"]!["MaximumRetryAttempts"]!);
    }

    [Fact]
    public void App_sends_traces_to_our_own_log_group()
    {
        var functions = Stacks.Find(stacks.App, "AWS::Lambda::Function").Where(f => ((string?)f["Handler"])!.StartsWith("Pounce.")).ToList();
        Assert.Equal(5, functions.Count);
        Assert.All(functions, function =>
        {
            var settings = function["Environment"]!["Variables"]!;
            Assert.Equal("https://xray.eu-west-2.amazonaws.com", (string?)settings["OTEL_EXPORTER_OTLP_ENDPOINT"]);
            Assert.Equal("eu-west-2", (string?)settings["TELEMETRY_SIGNING_REGION"]);
            Assert.Contains("x-aws-log-group=", settings["OTEL_EXPORTER_OTLP_HEADERS"]!.ToJsonString());
            // Lambda's own tracing would split each trace in two.
            Assert.Null(function["TracingConfig"]);
        });
    }

    [Fact]
    public void Logs_are_kept_for_two_weeks()
    {
        var groups = Stacks.Find(stacks.App, "AWS::Logs::LogGroup");
        Assert.NotEmpty(groups);
        Assert.All(groups, group => Assert.Equal(14, (int)group["RetentionInDays"]!));
        // Without its own group, a Lambda gets one that keeps logs for ever.
        Assert.All(Stacks.Find(stacks.App, "AWS::Lambda::Function"), function => Assert.NotNull(function["LoggingConfig"]?["LogGroup"]));
    }

    [Fact]
    public void Spending_alerts_are_sent_at_half_80_percent_and_all_of_20_dollars()
    {
        var budget = Assert.Single(Stacks.Find(stacks.Data, "AWS::Budgets::Budget"));
        Assert.Equal(20, (int)budget["Budget"]!["BudgetLimit"]!["Amount"]!);
        Assert.Equal("USD", (string?)budget["Budget"]!["BudgetLimit"]!["Unit"]);
        var alerts = budget["NotificationsWithSubscribers"]!.AsArray();
        Assert.Equal([50, 80, 100], alerts.Select(a => (int)a!["Notification"]!["Threshold"]!));
        Assert.All(alerts, alert => Assert.Equal("EMAIL", (string?)alert!["Subscribers"]![0]!["SubscriptionType"]));
    }
}
