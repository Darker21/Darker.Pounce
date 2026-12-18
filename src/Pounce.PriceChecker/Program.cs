using Amazon.Lambda.Core;
using Amazon.Lambda.RuntimeSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pounce.Core.Checks;

await using var services = new ServiceCollection()
    .AddLogging(logging => logging.AddSimpleConsole(options => options.SingleLine = true))
    .AddScoped<IPriceCheckJob, PriceCheckJob>()
    .BuildServiceProvider(validateScopes: true);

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

async Task RunOnceAsync(CancellationToken cancellationToken)
{
    await using var scope = services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<IPriceCheckJob>().RunAsync(cancellationToken);
}
