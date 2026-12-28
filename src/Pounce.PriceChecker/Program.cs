using System.Diagnostics;
using System.Text.Json;
using Amazon.Lambda.Core;
using Amazon.Lambda.RuntimeSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;
using Pounce.Core.Alerts;
using Pounce.Core.Checks;
using Pounce.Core.Data;
using Pounce.Core.Sources;
using Pounce.Core.Telemetry;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

var configuration = new ConfigurationBuilder().AddUserSecrets<Program>().AddEnvironmentVariables().Build();

// The same package runs the price checker and each channel's Lambda, so there's only one to build and deploy.
var channel = configuration["Channel"];

var setup = new ServiceCollection()
    .AddLogging(logging => logging
        .AddSimpleConsole(options => options.SingleLine = true)
        // These lines include full addresses, which can hold secrets.
        .AddFilter("System.Net.Http.HttpClient", LogLevel.Warning))
    .AddPounceTelemetry()
    .AddPounceDatabase(configuration)
    .AddSingleton(TimeProvider.System)
    .AddScoped<IPriceCheckJob, PriceCheckJob>()
    .AddAlertPublishing(configuration);
if (channel is not null) setup.AddAlertChannel(channel, configuration);
else
{
    await setup.AddPriceSourcesAsync(configuration);
    setup.AddScoped<WatchCleanup>();
    // Only where there's a key for webhooks, so running the checker locally changes nothing on Discord.
    if (configuration["Discord:KeyId"] is { Length: > 0 }) setup.AddDiscordWebhooks(configuration).AddScoped<DiscordCleanup>();
}
await using var services = setup.BuildServiceProvider(validateScopes: true);

// There's no web host here to start tracing, so ask for it directly.
services.GetRequiredService<TracerProvider>();

// Lambda sets this variable. Without it, run one round and stop.
if (Environment.GetEnvironmentVariable("AWS_LAMBDA_RUNTIME_API") is null)
{
    await RunOnceAsync(null);
    return;
}

using var bootstrap = LambdaBootstrapBuilder.Create(async (Stream input, ILambdaContext context) =>
{
    if (channel is not null)
    {
        await SendAsync(input, context.RemainingTime - TimeSpan.FromSeconds(2));
        return;
    }
    // Stop a few seconds before Lambda would, so the jobs can finish tidily.
    await RunOnceAsync(context.RemainingTime - TimeSpan.FromSeconds(5));
}).Build();
await bootstrap.RunAsync();

// Null means no time limit.
async Task RunOnceAsync(TimeSpan? time)
{
    // Checks stop early, so alerts they find can still be published in this run.
    var publishing = TimeSpan.FromSeconds(30);
    using var sending = time is { } all ? new CancellationTokenSource(Max(all)) : new CancellationTokenSource();
    using var checking = time is { } most ? new CancellationTokenSource(Max(most - publishing)) : new CancellationTokenSource();
    await using var scope = services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<IPriceCheckJob>().RunAsync(checking.Token);
    if (scope.ServiceProvider.GetService<IAlertDispatch>() is { } dispatch) await dispatch.RunAsync(sending.Token);
    if (scope.ServiceProvider.GetService<DiscordCleanup>() is { } cleanup) await cleanup.RunAsync(sending.Token);
    await scope.ServiceProvider.GetRequiredService<WatchCleanup>().RunAsync(sending.Token);
}

// Lambda tries a failed batch twice more, then keeps it in the dead-letter queue.
async Task SendAsync(Stream input, TimeSpan time)
{
    using var timeout = new CancellationTokenSource(Max(time));
    using var snsEvent = await JsonDocument.ParseAsync(input, cancellationToken: timeout.Token);
    foreach (var (id, trace, test) in SnsDeliveries.Read(snsEvent))
    {
        using var sending = PounceTelemetry.Source.StartActivity($"send {channel}{(test ? " test" : "")}", ActivityKind.Consumer, trace);
        await using var scope = services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<AlertSender>();
        await (test ? sender.SendTestAsync(id, timeout.Token) : sender.SendAsync(id, timeout.Token));
    }
}

static TimeSpan Max(TimeSpan time) => time > TimeSpan.Zero ? time : TimeSpan.Zero;
