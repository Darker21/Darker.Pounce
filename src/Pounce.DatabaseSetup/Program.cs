using Amazon.Lambda.Core;
using Amazon.Lambda.RuntimeSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;
using Pounce.Core.Data;
using Pounce.Core.Telemetry;

// Creates or updates the tables. On AWS, every deployment that changes it runs it before the new app starts.
var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();

await using var services = new ServiceCollection()
    .AddLogging(logging => logging.AddSimpleConsole(options => options.SingleLine = true))
    .AddPounceTelemetry()
    .AddPounceDatabase(configuration)
    .AddSingleton<DatabaseSetup>()
    .BuildServiceProvider(validateScopes: true);

// There's no web host here to start tracing, so ask for it directly.
services.GetRequiredService<TracerProvider>();

var setup = services.GetRequiredService<DatabaseSetup>();
var awsRoles = (configuration["Database:AwsRoles"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

// Lambda sets this variable. Without it, run once and stop.
if (Environment.GetEnvironmentVariable("AWS_LAMBDA_RUNTIME_API") is null)
{
    await setup.RunAsync(awsRoles, CancellationToken.None);
    return;
}

using var bootstrap = LambdaBootstrapBuilder.Create(async (Stream _, ILambdaContext context) =>
{
    // Stop a few seconds before Lambda would, so the deployment gets a clear error.
    using var timeout = new CancellationTokenSource(context.RemainingTime - TimeSpan.FromSeconds(5));
    await setup.RunAsync(awsRoles, timeout.Token);
}).Build();
await bootstrap.RunAsync();
