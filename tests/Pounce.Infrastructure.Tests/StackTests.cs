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
        foreach (var folder in new[] { "api", "price-checker", "web/wwwroot" })
        {
            var path = Directory.CreateDirectory(Path.Combine(_folder, folder)).FullName;
            File.WriteAllText(Path.Combine(path, "placeholder.txt"), folder);
        }
        File.WriteAllText(Path.Combine(_folder, "web/wwwroot", "index.html"), "<script type=\"importmap\">{\r\n}</script>");
        var app = new App();
        var environment = new Amazon.CDK.Environment { Account = "111111111111", Region = "eu-west-2" };
        var data = new DataStack(app, "Data", new StackProps { Env = environment });
        var site = new AppStack(app, "App", new AppStackProps { Env = environment, Data = data, PublishFolder = _folder });
        Data = Template.FromStack(data);
        App = Template.FromStack(site);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>The properties of every resource of one type.</summary>
    public static List<JsonNode> Find(Template template, string type) =>
        JsonSerializer.SerializeToNode(template.ToJSON())!["Resources"]!.AsObject()
            .Where(r => (string?)r.Value!["Type"] == type).Select(r => r.Value!["Properties"]!).ToList();
}

public class StackTests(Stacks stacks) : IClassFixture<Stacks>
{
    [Fact]
    public void People_cannot_sign_themselves_up()
    {
        var pool = Assert.Single(Stacks.Find(stacks.Data, "AWS::Cognito::UserPool"));
        Assert.True((bool)pool["AdminCreateUserConfig"]!["AllowAdminCreateUserOnly"]!);
    }

    [Fact]
    public void Invitation_email_links_to_the_website_and_keeps_the_password_apart()
    {
        var email = InvitationEmail("https://pounce.example");

        Assert.Contains("<a href=\"https://pounce.example\">https://pounce.example</a>", email);
        Assert.Contains("{username}", email);
        // Punctuation next to the password looks like part of it.
        Assert.Contains(">{####}</pre>", email);
    }

    [Fact]
    public void Invitation_email_leaves_out_the_link_until_there_is_a_website()
    {
        var email = InvitationEmail(null);

        Assert.DoesNotContain("<a", email);
        Assert.Contains("{####}", email);
    }

    private static string InvitationEmail(string? websiteAddress)
    {
        var app = new App();
        if (websiteAddress is not null) app.Node.SetContext("websiteAddress", websiteAddress);
        var data = Template.FromStack(new DataStack(app, "Data", new StackProps()));
        return (string)Assert.Single(Stacks.Find(data, "AWS::Cognito::UserPool"))["AdminCreateUserConfig"]!["InviteMessageTemplate"]!["EmailMessage"]!;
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
    public void App_cannot_change_the_database_structure()
    {
        var policies = JsonSerializer.Serialize(stacks.App.ToJSON());
        Assert.Contains("dsql:DbConnect", policies);
        Assert.DoesNotContain("dsql:DbConnectAdmin", policies);
        Assert.DoesNotContain("dsql:*", policies);
    }

    [Fact]
    public void App_sends_traces_to_our_own_log_group()
    {
        var functions = Stacks.Find(stacks.App, "AWS::Lambda::Function").Where(f => ((string?)f["Handler"])!.StartsWith("Pounce.")).ToList();
        Assert.Equal(2, functions.Count);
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
