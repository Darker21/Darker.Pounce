using Amazon.CDK;
using Amazon.CDK.AWS.Apigatewayv2;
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
using Amazon.CDK.AwsApigatewayv2Authorizers;
using Amazon.CDK.AwsApigatewayv2Integrations;
using Constructs;
using Distribution = Amazon.CDK.AWS.CloudFront.Distribution;
using Function = Amazon.CDK.AWS.Lambda.Function;
using FunctionProps = Amazon.CDK.AWS.Lambda.FunctionProps;
using HttpMethod = Amazon.CDK.AWS.Apigatewayv2.HttpMethod;

namespace Pounce.Infrastructure;

public sealed class AppStackProps : StackProps
{
    public required DataStack Data { get; init; }

    /// <summary>Holds the published web, api and price-checker folders.</summary>
    public required string PublishFolder { get; init; }
}

/// <summary>The parts that are safe to replace on any deployment.</summary>
public sealed class AppStack : Stack
{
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

        var apiFunction = AddFunction("Api", "Pounce.Api", "api", Duration.Seconds(29));
        var priceChecker = AddFunction("PriceChecker", "Pounce.PriceChecker", "price-checker", Duration.Minutes(5));

        // A missed round is picked up by the next one, so don't retry.
        _ = new Schedule(this, "PriceCheckSchedule", new ScheduleProps
        {
            Description = "Starts a round of price checks",
            Schedule = ScheduleExpression.Rate(Duration.Minutes(15)),
            Target = new LambdaInvoke(priceChecker, new ScheduleTargetBaseProps { RetryAttempts = 0 }),
        });

        var api = new HttpApi(this, "HttpApi", new HttpApiProps { CreateDefaultStage = false });
        _ = new HttpStage(this, "DefaultStage", new HttpStageProps
        {
            HttpApi = api,
            StageName = "$default",
            AutoDeploy = true,
            Throttle = new ThrottleSettings { RateLimit = 20, BurstLimit = 40 },
        });

        var website = AddWebsite(api);

        var signIn = new UserPoolClient(this, "WebSignIn", new UserPoolClientProps
        {
            UserPool = props.Data.Users,
            GenerateSecret = false,
            PreventUserExistenceErrors = true,
            OAuth = new OAuthSettings
            {
                Flows = new OAuthFlows { AuthorizationCodeGrant = true },
                Scopes = [OAuthScope.OPENID, OAuthScope.EMAIL, OAuthScope.PROFILE],
                CallbackUrls = [$"https://{website.DistributionDomainName}/authentication/login-callback"],
                LogoutUrls = [$"https://{website.DistributionDomainName}/authentication/logout-callback"],
            },
        });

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

        _ = new CfnOutput(this, "WebsiteAddress", new CfnOutputProps { Value = $"https://{website.DistributionDomainName}" });
    }

    private Function AddFunction(string id, string assembly, string folder, Duration timeout)
    {
        var database = _props.Data.Database;
        var function = new Function(this, id, new FunctionProps
        {
            Runtime = Runtime.DOTNET_10,
            Architecture = Architecture.ARM_64,
            Handler = assembly,
            Code = Code.FromAsset(Path.Combine(_props.PublishFolder, folder)),
            MemorySize = 512,
            Timeout = timeout,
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
        // Ordinary access only. Changing tables needs dsql:DbConnectAdmin, which the app never has.
        function.AddToRolePolicy(new PolicyStatement(new PolicyStatementProps
        {
            Actions = ["dsql:DbConnect"],
            Resources = [database.AttrResourceArn],
        }));
        // X-Ray writes to the log group as this function, so it needs both. The X-Ray action can't be limited to a resource.
        function.AddToRolePolicy(new PolicyStatement(new PolicyStatementProps { Actions = ["xray:PutTraceSegments"], Resources = ["*"] }));
        _traces.GrantWrite(function);
        return function;
    }

    private Distribution AddWebsite(HttpApi api)
    {
        var files = new Bucket(this, "WebsiteFiles", new BucketProps
        {
            BlockPublicAccess = BlockPublicAccess.BLOCK_ALL,
            EnforceSSL = true,
            // CDK's automatic emptying adds a Lambda whose logs never expire, so empty and delete this by hand if the stack goes.
            RemovalPolicy = RemovalPolicy.RETAIN,
        });

        // Sends addresses such as /budget to the app. CloudFront's error pages would do this too, but
        // they'd also replace the API's own 403 and 404 answers.
        var routes = new Amazon.CDK.AWS.CloudFront.Function(this, "AppRoutes", new Amazon.CDK.AWS.CloudFront.FunctionProps
        {
            Runtime = FunctionRuntime.JS_2_0,
            Code = FunctionCode.FromInline("""
                function handler(event) {
                  var request = event.request;
                  if (!request.uri.split('/').pop().includes('.')) request.uri = '/index.html';
                  return request;
                }
                """),
        });

        var distribution = new Distribution(this, "Website", new DistributionProps
        {
            Comment = "Pounce",
            DefaultRootObject = "index.html",
            PriceClass = PriceClass.PRICE_CLASS_100,
            DefaultBehavior = new BehaviorOptions
            {
                Origin = S3BucketOrigin.WithOriginAccessControl(files),
                ViewerProtocolPolicy = ViewerProtocolPolicy.REDIRECT_TO_HTTPS,
                ResponseHeadersPolicy = ResponseHeadersPolicy.SECURITY_HEADERS,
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
                    ResponseHeadersPolicy = ResponseHeadersPolicy.SECURITY_HEADERS,
                },
            },
        });

        _ = new BucketDeployment(this, "UploadWebsite", new BucketDeploymentProps
        {
            Sources = [Source.Asset(Path.Combine(_props.PublishFolder, "web", "wwwroot"))],
            DestinationBucket = files,
            Distribution = distribution,
            // Browsers check for a new version each time, so nobody is left on an old one.
            CacheControl = [Amazon.CDK.AWS.S3.Deployment.CacheControl.NoCache()],
            MemoryLimit = 512,
            LogGroup = new LogGroup(this, "UploadLogs", new LogGroupProps
            {
                Retention = RetentionDays.TWO_WEEKS,
                RemovalPolicy = RemovalPolicy.DESTROY,
            }),
        });
        return distribution;
    }
}
