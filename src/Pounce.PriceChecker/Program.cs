using Amazon.Lambda.Core;
using Amazon.Lambda.RuntimeSupport;
using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;
using Pounce.Core.Checks;
using Pounce.Core.Data;
using Pounce.Core.Sources;
using Pounce.Core.Telemetry;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

var configuration = new ConfigurationBuilder().AddUserSecrets<Program>().AddEnvironmentVariables().Build();
var canopyKey = await ReadCanopyKeyAsync();

var setup = new ServiceCollection()
    .AddLogging(logging => logging
        .AddSimpleConsole(options => options.SingleLine = true)
        // These lines include full addresses, which can hold secrets.
        .AddFilter("System.Net.Http.HttpClient", LogLevel.Warning))
    .AddPounceTelemetry()
    .AddPounceDatabase(configuration)
    .AddSingleton(TimeProvider.System)
    .AddSingleton<IPriceSource, ManualEntry>()
    .AddSingleton<IPriceSources, PriceSources>()
    .AddScoped<IPriceCheckJob, PriceCheckJob>();
// Without a key, Canopy is left out and nothing asks it for prices.
if (canopyKey is not null) setup.AddSingleton<IPriceSource>(_ => new Canopy(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, canopyKey));
await using var services = setup.BuildServiceProvider(validateScopes: true);

// There's no web host here to start tracing, so ask for it directly.
services.GetRequiredService<TracerProvider>();

// Lambda sets this variable. Without it, run one round and stop.
if (Environment.GetEnvironmentVariable("AWS_LAMBDA_RUNTIME_API") is null)
{
    await RunOnceAsync(CancellationToken.None);
    return;
}

using var bootstrap = LambdaBootstrapBuilder.Create(async (Stream _, ILambdaContext context) =>
{
    // Stop a few seconds before Lambda would, so the job can finish tidily.
    var time = context.RemainingTime - TimeSpan.FromSeconds(5);
    using var timeout = new CancellationTokenSource(time > TimeSpan.Zero ? time : TimeSpan.Zero);
    await RunOnceAsync(timeout.Token);
}).Build();
await bootstrap.RunAsync();

// User secrets hold the key locally, and AWS Parameter Store holds it when deployed.
async Task<string?> ReadCanopyKeyAsync()
{
    if (configuration["Canopy:ApiKey"] is { Length: > 0 } local) return local;
    if (configuration["Canopy:ApiKeyParameter"] is not { Length: > 0 } name) return null;
    try
    {
        using var store = new AmazonSimpleSystemsManagementClient();
        return (await store.GetParameterAsync(new GetParameterRequest { Name = name, WithDecryption = true })).Parameter.Value.Trim();
    }
    catch (ParameterNotFoundException)
    {
        return null;
    }
}

async Task RunOnceAsync(CancellationToken cancellationToken)
{
    await using var scope = services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<IPriceCheckJob>().RunAsync(cancellationToken);
}
