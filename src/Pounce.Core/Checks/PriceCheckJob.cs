using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Pounce.Core.Telemetry;

namespace Pounce.Core.Checks;

/// <summary>One scheduled round of price checks. Whatever runs the timer calls this.</summary>
public interface IPriceCheckJob
{
    Task RunAsync(CancellationToken cancellationToken);
}

public sealed class PriceCheckJob(ILogger<PriceCheckJob> logger) : IPriceCheckJob
{
    public Task RunAsync(CancellationToken cancellationToken)
    {
        using var round = PounceTelemetry.Source.StartActivity("price check round", ActivityKind.Consumer);
        // Milestone 3 adds the checks.
        logger.LogInformation("No price sources are set up, so nothing was checked");
        return Task.CompletedTask;
    }
}
