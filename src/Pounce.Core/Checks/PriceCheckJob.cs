using Microsoft.Extensions.Logging;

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
        // Milestone 3 adds the checks.
        logger.LogInformation("No price sources are set up, so nothing was checked");
        return Task.CompletedTask;
    }
}
