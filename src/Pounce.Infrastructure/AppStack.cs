using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Amazon.CDK;
using Amazon.CDK.AWS.Apigatewayv2;
using Amazon.CDK.AWS.CertificateManager;
using Amazon.CDK.AWS.CloudFront;
using Amazon.CDK.AWS.CloudFront.Origins;
using Amazon.CDK.AWS.Cognito;
using Amazon.CDK.AWS.IAM;
using Amazon.CDK.AWS.Lambda;
using Amazon.CDK.AWS.Logs;
using Amazon.CDK.AWS.S3;
using Amazon.CDK.AWS.S3.Deployment;
using Amazon.CDK.AWS.Scheduler;
using Amazon.CDK.AWS.Scheduler.Targets;
using Amazon.CDK.AWS.SNS;
using Amazon.CDK.AWS.SNS.Subscriptions;
using Amazon.CDK.AWS.SQS;
using Amazon.CDK.AwsApigatewayv2Authorizers;
using Amazon.CDK.AwsApigatewayv2Integrations;
using Amazon.CDK.Triggers;
using Constructs;
using Distribution = Amazon.CDK.AWS.CloudFront.Distribution;
using Function = Amazon.CDK.AWS.Lambda.Function;
using FunctionProps = Amazon.CDK.AWS.Lambda.FunctionProps;
using HttpMethod = Amazon.CDK.AWS.Apigatewayv2.HttpMethod;
using SubscriptionFilter = Amazon.CDK.AWS.SNS.SubscriptionFilter;

namespace Pounce.Infrastructure;

public sealed class AppStackProps : StackProps
{
    public required DataStack Data { get; init; }

    /// <summary>Holds the published web, api, price-checker and database-setup folders.</summary>
    public required string PublishFolder { get; init; }
}

/// <summary>The parts that are safe to replace on any deployment.</summary>
public sealed class AppStack : Stack
{
    private const string CanopyKey = "/pounce/canopy-api-key";
    private const string DiscordSecret = "/pounce/discord-client-secret";

    /// <summary>The same as SnsAlertPublisher.ChannelAttribute. This project can't use Pounce.Core.</summary>
    private const string SnsAlertChannel = "channel";

    private readonly AppStackProps _props;
    private readonly LogGroup _traces;

    public AppStack(Construct scope, string id, AppStackProps props) : base(scope, id, props)
    {
        _props = props;
        _traces = new LogGroup(this, "Traces", new LogGroupProps
        {
            Retention = RetentionDays.TWO_WEEKS,
            RemovalPolicy = RemovalPolicy.DESTROY,
        });

        // Someone is waiting for this one. More memory also means more processing power, so a cold start takes half as long.
        var apiFunction = AddFunction("Api", "Pounce.Api", "api", Duration.Seconds(29), memory: 1024);
        var priceChecker = AddFunction("PriceChecker", "Pounce.PriceChecker", "price-checker", Duration.Minutes(5));
        // The Owner adds the key by hand, so it's never in the code or a template.
        foreach (var function in new[] { apiFunction, priceChecker })
        {
            function.AddEnvironment("Canopy__ApiKeyParameter", CanopyKey);
            function.AddToRolePolicy(new PolicyStatement(new PolicyStatementProps
            {
                Actions = ["ssm:GetParameter"],
                Resources = [FormatArn(new ArnComponents { Service = "ssm", Resource = "parameter", ResourceName = CanopyKey.TrimStart('/') })],
            }));
        }
        // Alerts go out through this. Each channel's Lambda subscribes, filtering on SnsAlertPublisher's channel attribute.
        // Messages carry only a delivery ID, so they aren't encrypted at rest.
        var alerts = new Topic(this, "Alerts", new TopicProps { EnforceSSL = true });
        // The API publishes only tests, which the channel sends without saving anything.
        foreach (var publisher in new[] { priceChecker, apiFunction })
        {
            alerts.GrantPublish(publisher);
            publisher.AddEnvironment("Alerts__TopicArn", alerts.TopicArn);
        }
        AddDatabaseSetup(apiFunction, priceChecker, AddEmailChannel(alerts), AddDiscordChannel(alerts, apiFunction, priceChecker));

        // A missed round is picked up by the next one, so don't retry.
        _ = new Schedule(this, "PriceCheckSchedule", new ScheduleProps
        {
            Description = "Starts a round of price checks",
            Schedule = ScheduleExpression.Rate(Duration.Hours(1)),
            Target = new LambdaInvoke(priceChecker, new ScheduleTargetBaseProps { RetryAttempts = 0 }),
        });

        var api = new HttpApi(this, "HttpApi", new HttpApiProps { ApiName = "Pounce", CreateDefaultStage = false });
        _ = new HttpStage(this, "DefaultStage", new HttpStageProps
        {
            HttpApi = api,
            StageName = "$default",
            AutoDeploy = true,
            Throttle = new ThrottleSettings { RateLimit = 20, BurstLimit = 40 },
        });

        var files = AddWebsiteFiles();
        var website = AddWebsite(api, files);

        var signIn = new UserPoolClient(this, "WebSignIn", new UserPoolClientProps
        {
            UserPool = props.Data.Users,
            GenerateSecret = false,
            PreventUserExistenceErrors = true,
            OAuth = new OAuthSettings
            {
                Flows = new OAuthFlows { AuthorizationCodeGrant = true },
                Scopes = [OAuthScope.OPENID, OAuthScope.EMAIL, OAuthScope.PROFILE],
                CallbackUrls = [$"https://{props.Data.WebsiteDomain}/authentication/login-callback"],
                LogoutUrls = [SignedOutAddress],
            },
        });

        // Without a style, Cognito's newer sign-in pages don't load. This is Cognito's own.
        _ = new CfnManagedLoginBranding(this, "SignInStyle", new CfnManagedLoginBrandingProps
        {
            UserPoolId = props.Data.Users.UserPoolId,
            ClientId = signIn.UserPoolClientId,
            UseCognitoProvidedValues = true,
        });
        apiFunction.AddEnvironment("Login__Authority", props.Data.Users.UserPoolProviderUrl);
        apiFunction.AddEnvironment("Login__ClientId", signIn.UserPoolClientId);
        UploadWebsite(files, website, signIn);

        // Every route needs a signed-in user unless it's listed separately. The API checks roles itself.
        var integration = new HttpLambdaIntegration("ApiIntegration", apiFunction);
        api.AddRoutes(new AddRoutesOptions
        {
            Path = "/api/{proxy+}",
            Methods = [HttpMethod.ANY],
            Integration = integration,
            Authorizer = new HttpJwtAuthorizer("SignedIn", props.Data.Users.UserPoolProviderUrl, new HttpJwtAuthorizerProps
            {
                JwtAudience = [signIn.UserPoolClientId],
            }),
        });
        api.AddRoutes(new AddRoutesOptions { Path = "/api/health", Methods = [HttpMethod.GET], Integration = integration });

        _ = new CfnOutput(this, "WebsiteAddress", new CfnOutputProps { Value = $"https://{props.Data.WebsiteDomain}" });
        // GitHub isn't in the UK, so its deployment check can't reach the API through the website.
        _ = new CfnOutput(this, "ApiAddress", new CfnOutputProps { Value = api.ApiEndpoint });
    }

    /// <summary>Cognito only signs people out to an address it already knows, so both places must match.</summary>
    private string SignedOutAddress => $"https://{_props.Data.WebsiteDomain}/authentication/logged-out";

    private Function AddEmailChannel(Topic alerts)
    {
        var email = AddChannel(alerts, "Email");
        email.AddEnvironment("Email__From", _props.Data.EmailFrom);
        email.AddEnvironment("Login__UserPoolId", _props.Data.Users.UserPoolId);
        _props.Data.EmailDomain.GrantSendEmail(email);
        _props.Data.Users.Grant(email, "cognito-idp:AdminGetUser");
        return email;
    }

    /// <summary>
    /// Webhooks are encrypted with the data stack's key: only the API can encrypt, and only the channel and the price
    /// checker's clean-up can read them. "Connect Discord" appears once cdk.json has the app's client ID and the Owner has
    /// saved its secret.
    /// </summary>
    private Function AddDiscordChannel(Topic alerts, Function apiFunction, Function priceChecker)
    {
        var discord = AddChannel(alerts, "Discord");
        var key = _props.Data.WebhookKey;
        key.GrantEncrypt(apiFunction);
        key.GrantDecrypt(discord);
        key.GrantDecrypt(priceChecker);
        foreach (var function in new[] { apiFunction, discord, priceChecker })
            function.AddEnvironment("Discord__KeyId", key.KeyArn);
        apiFunction.AddEnvironment("Discord__ClientId", Node.TryGetContext("discordClientId") as string ?? "");
        apiFunction.AddEnvironment("Discord__RedirectAddress", $"https://{_props.Data.WebsiteDomain}/alerts/discord");
        apiFunction.AddEnvironment("Discord__ClientSecretParameter", DiscordSecret);
        apiFunction.AddToRolePolicy(new PolicyStatement(new PolicyStatementProps
        {
            Actions = ["ssm:GetParameter"],
            Resources = [FormatArn(new ArnComponents { Service = "ssm", Resource = "parameter", ResourceName = DiscordSecret.TrimStart('/') })],
        }));
        return discord;
    }

    /// <summary>
    /// Runs the price checker's package as one channel, started by SNS for that channel's deliveries. Lambda tries a
    /// failed one twice more, then keeps it in a dead-letter queue for two weeks.
    /// </summary>
    private Function AddChannel(Topic alerts, string channel)
    {
        var failed = new Queue(this, $"{channel}DeadLetters", new QueueProps { RetentionPeriod = Duration.Days(14), EnforceSSL = true });
        var function = AddFunction(channel, "Pounce.PriceChecker", "price-checker", Duration.Seconds(30), deadLetters: failed);
        function.AddEnvironment("Channel", channel);
        function.AddEnvironment("Website__Address", $"https://{_props.Data.WebsiteDomain}");
        alerts.AddSubscription(new LambdaSubscription(function, new LambdaSubscriptionProps
        {
            FilterPolicy = new Dictionary<string, SubscriptionFilter>
            {
                [SnsAlertChannel] = SubscriptionFilter.StringFilter(new StringConditions { Allowlist = [channel] }),
            },
        }));
        return function;
    }

    private Function AddFunction(
        string id, string assembly, string folder, Duration timeout, string databaseAccess = "dsql:DbConnect", int memory = 512, Queue? deadLetters = null)
    {
        var database = _props.Data.Database;
        var function = new Function(this, id, new FunctionProps
        {
            Runtime = Runtime.DOTNET_10,
            Architecture = Architecture.ARM_64,
            Handler = assembly,
            Code = Code.FromAsset(Path.Combine(_props.PublishFolder, folder)),
            MemorySize = memory,
            Timeout = timeout,
            DeadLetterQueue = deadLetters,
            LogGroup = new LogGroup(this, $"{id}Logs", new LogGroupProps
            {
                Retention = RetentionDays.TWO_WEEKS,
                RemovalPolicy = RemovalPolicy.DESTROY,
            }),
            // Lambda's own "active tracing" stays off: it uses an older format, which would split each trace in two.
            Environment = new Dictionary<string, string>
            {
                ["Database__Host"] = $"{database.AttrIdentifier}.dsql.{Region}.on.aws",
                ["OTEL_SERVICE_NAME"] = $"pounce-{folder}",
                ["OTEL_EXPORTER_OTLP_ENDPOINT"] = $"https://xray.{Region}.amazonaws.com",
                ["OTEL_EXPORTER_OTLP_HEADERS"] = $"x-aws-log-group={_traces.LogGroupName},x-aws-log-stream={folder}",
                ["TELEMETRY_SIGNING_REGION"] = Region,
            },
        });
        // Changing tables needs dsql:DbConnectAdmin, which only the database setup has.
        function.AddToRolePolicy(new PolicyStatement(new PolicyStatementProps
        {
            Actions = [databaseAccess],
            Resources = [database.AttrResourceArn],
        }));
        // X-Ray writes to the log group as this function, so it needs both. The X-Ray action can't be limited to a resource.
        function.AddToRolePolicy(new PolicyStatement(new PolicyStatementProps { Actions = ["xray:PutTraceSegments"], Resources = ["*"] }));
        _traces.GrantWrite(function);
        return function;
    }

    /// <summary>
    /// Updates the tables before any new app code starts. If it fails, so does the deployment. AWS then puts the old
    /// app back but not the old tables, so every migration must also work with the version before it.
    /// </summary>
    private void AddDatabaseSetup(params Function[] app)
    {
        var setup = AddFunction("DatabaseSetup", "Pounce.DatabaseSetup", "database-setup", Duration.Minutes(10), "dsql:DbConnectAdmin");
        setup.AddEnvironment("Database__User", "admin");
        setup.AddEnvironment("Database__AwsRoles", string.Join(",", app.Select(function => function.Role!.RoleArn)));

        var trigger = new Trigger(this, "RunDatabaseSetup", new TriggerProps
        {
            Handler = setup,
            // Longer than the function has. Giving up sooner could start a second run while the first is still going.
            Timeout = Duration.Minutes(11),
        });
        // Only the functions themselves wait. Their roles must exist first, so they can be linked to the database user.
        foreach (var function in app) function.Node.DefaultChild!.Node.AddDependency(trigger);

        // CDK's helper would otherwise keep its logs for ever.
        var helperLogs = new LogGroup(this, "RunDatabaseSetupLogs", new LogGroupProps
        {
            Retention = RetentionDays.TWO_WEEKS,
            RemovalPolicy = RemovalPolicy.DESTROY,
        });
        var helper = (CfnResource)Node.FindChild("AWSCDK.TriggerCustomResourceProviderCustomResourceProvider").Node.FindChild("Handler");
        foreach (var part in new[] { helper, (CfnResource)helper.Node.Scope!.Node.FindChild("Role") })
        {
            // CDK can't tag this helper in the usual way.
            part.AddPropertyOverride("Tags", new[] { new Dictionary<string, object> { ["Key"] = "Name", ["Value"] = PounceTags.NameOf(part) } });
        }
        helper.AddPropertyOverride("LoggingConfig", new Dictionary<string, object> { ["LogGroup"] = helperLogs.LogGroupName });
    }

    private Bucket AddWebsiteFiles() =>
        new(this, "WebsiteFiles", new BucketProps
        {
            BlockPublicAccess = BlockPublicAccess.BLOCK_ALL,
            EnforceSSL = true,
            // CDK's automatic emptying adds a Lambda whose logs never expire, so empty and delete this by hand if the stack goes.
            RemovalPolicy = RemovalPolicy.RETAIN,
        });

    private Distribution AddWebsite(HttpApi api, Bucket files)
    {
        // Sends addresses such as /budget to the app. CloudFront's error pages would do this too, but
        // they'd also replace the API's own 403 and 404 answers. Sign-in only works at Pounce's own address, so
        // links to CloudFront's address go there.
        var routes = new Amazon.CDK.AWS.CloudFront.Function(this, "AppRoutes", new Amazon.CDK.AWS.CloudFront.FunctionProps
        {
            Runtime = FunctionRuntime.JS_2_0,
            Code = FunctionCode.FromInline($$"""
                function handler(event) {
                  var request = event.request;
                  if (request.headers.host.value !== '{{_props.Data.WebsiteDomain}}')
                    return { statusCode: 302, headers: { location: { value: 'https://{{_props.Data.WebsiteDomain}}' + request.uri } } };
                  if (!request.uri.split('/').pop().includes('.')) request.uri = '/index.html';
                  return request;
                }
                """),
        });

        var security = AddSecurityHeaders();

        return new Distribution(this, "Website", new DistributionProps
        {
            Comment = "Pounce",
            DomainNames = [_props.Data.WebsiteDomain],
            // CloudFront only takes certificates from Virginia. It was requested by hand, because this stack is in London.
            Certificate = Certificate.FromCertificateArn(this, "Certificate", FormatArn(new ArnComponents
            {
                Service = "acm",
                Region = "us-east-1",
                Resource = "certificate",
                ResourceName = (string)Node.GetContext("certificateId"),
            })),
            MinimumProtocolVersion = SecurityPolicyProtocol.TLS_V1_2_2021,
            DefaultRootObject = "index.html",
            PriceClass = PriceClass.PRICE_CLASS_100,
            // Everyone else gets a 403, which the Deploy workflow's last check expects.
            GeoRestriction = GeoRestriction.Allowlist("GB"),
            DefaultBehavior = new BehaviorOptions
            {
                Origin = S3BucketOrigin.WithOriginAccessControl(files),
                ViewerProtocolPolicy = ViewerProtocolPolicy.REDIRECT_TO_HTTPS,
                ResponseHeadersPolicy = security,
                FunctionAssociations = [new FunctionAssociation { EventType = FunctionEventType.VIEWER_REQUEST, Function = routes }],
            },
            // Same address as the site, so the browser needs no cross-site permissions.
            AdditionalBehaviors = new Dictionary<string, IBehaviorOptions>
            {
                ["/api/*"] = new BehaviorOptions
                {
                    Origin = new HttpOrigin($"{api.ApiId}.execute-api.{Region}.amazonaws.com"),
                    ViewerProtocolPolicy = ViewerProtocolPolicy.HTTPS_ONLY,
                    AllowedMethods = AllowedMethods.ALLOW_ALL,
                    CachePolicy = CachePolicy.CACHING_DISABLED,
                    OriginRequestPolicy = OriginRequestPolicy.ALL_VIEWER_EXCEPT_HOST_HEADER,
                    ResponseHeadersPolicy = security,
                },
            },
        });

    }

    /// <summary>
    /// Limits what the pages may load and where they may send data. Sign-in tokens are kept in the browser,
    /// so this makes it much harder for injected code to run or to send them elsewhere.
    /// </summary>
    private ResponseHeadersPolicy AddSecurityHeaders()
    {
        var signIn = _props.Data.SignInAddress.BaseUrl();
        // Blazor writes one script into the page itself. Allow exactly that one, by its fingerprint.
        var page = File.ReadAllText(Path.Combine(_props.PublishFolder, "web", "wwwroot", "index.html")).ReplaceLineEndings("\n");
        var script = Regex.Match(page, "<script type=\"importmap\">(.*?)</script>", RegexOptions.Singleline);
        if (!script.Success) throw new InvalidOperationException("The published page has no import map, so its security policy can't be written.");
        var fingerprint = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script.Groups[1].Value)));

        return new ResponseHeadersPolicy(this, "SecurityHeaders", new ResponseHeadersPolicyProps
        {
            SecurityHeadersBehavior = new ResponseSecurityHeadersBehavior
            {
                ContentSecurityPolicy = new ResponseHeadersContentSecurityPolicy
                {
                    Override = true,
                    ContentSecurityPolicy = string.Join("; ",
                        "default-src 'self'",
                        $"script-src 'self' 'wasm-unsafe-eval' 'sha256-{fingerprint}'",
                        // MudBlazor sets styles on elements as it runs.
                        "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com",
                        "font-src 'self' https://fonts.gstatic.com",
                        "img-src 'self' data:",
                        $"connect-src 'self' {signIn}",
                        $"frame-src 'self' {signIn}",
                        "frame-ancestors 'self'",
                        "form-action 'self'",
                        "base-uri 'self'",
                        "object-src 'none'"),
                },
                ContentTypeOptions = new ResponseHeadersContentTypeOptions { Override = true },
                FrameOptions = new ResponseHeadersFrameOptions { FrameOption = HeadersFrameOption.SAMEORIGIN, Override = true },
                ReferrerPolicy = new ResponseHeadersReferrerPolicy { ReferrerPolicy = HeadersReferrerPolicy.STRICT_ORIGIN_WHEN_CROSS_ORIGIN, Override = true },
                StrictTransportSecurity = new ResponseHeadersStrictTransportSecurity { AccessControlMaxAge = Duration.Days(365), Override = true },
            },
        });
    }

    private void UploadWebsite(Bucket files, Distribution website, UserPoolClient client)
    {
        var provider = _props.Data.Users.UserPoolProviderUrl;
        var signIn = _props.Data.SignInAddress.BaseUrl();
        var settings = new Dictionary<string, object>
        {
            ["login"] = new Dictionary<string, object>
            {
                ["authority"] = provider,
                ["clientId"] = client.UserPoolClientId,
                ["metadataAddress"] = "login-provider.json",
            },
        };
        // The same details Cognito publishes, plus its sign-out address, which needs its own parameters.
        var metadata = new Dictionary<string, object>
        {
            ["issuer"] = provider,
            ["authorization_endpoint"] = $"{signIn}/oauth2/authorize",
            ["token_endpoint"] = $"{signIn}/oauth2/token",
            ["userinfo_endpoint"] = $"{signIn}/oauth2/userInfo",
            ["jwks_uri"] = $"{provider}/.well-known/jwks.json",
            ["end_session_endpoint"] = $"{signIn}/logout?client_id={client.UserPoolClientId}&logout_uri={SignedOutAddress}",
        };
        _ = new BucketDeployment(this, "UploadWebsite", new BucketDeploymentProps
        {
            Sources =
            [
                Source.Asset(Path.Combine(_props.PublishFolder, "web", "wwwroot")),
                Source.JsonData("settings.json", settings),
                Source.JsonData("login-provider.json", metadata),
            ],
            DestinationBucket = files,
            Distribution = website,
            // Browsers check for a new version each time, so nobody is left on an old one.
            CacheControl = [Amazon.CDK.AWS.S3.Deployment.CacheControl.NoCache()],
            MemoryLimit = 512,
            LogGroup = new LogGroup(this, "UploadLogs", new LogGroupProps
            {
                Retention = RetentionDays.TWO_WEEKS,
                RemovalPolicy = RemovalPolicy.DESTROY,
            }),
        });
    }
}
