using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pounce.Core.Alerts;

namespace Pounce.Core.Data;

/// <summary>
/// Deletes watches for good once they've been stopped for long enough, and browsers once removing them can't be undone.
/// Runs after each round of checks.
/// </summary>
public sealed class WatchCleanup(IPounceDatabase databases, TimeProvider clock, ILogger<WatchCleanup> logger)
{
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(30);

    /// <summary>The most one run deletes. The rest wait for the next hour.</summary>
    private const int MostPerRun = 100;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var undoable = clock.GetUtcNow() - DiscordCleanup.UndoTime;
        await database.NotificationBrowsers.Where(b => b.RemovedAt < undoable).ExecuteDeleteAsync(cancellationToken);

        var before = clock.GetUtcNow() - KeptFor;
        // Everyone's, but each is then deleted by its owner's ID as well as its own.
        var old = await database.ProductWatches.Where(w => w.StoppedAt < before)
            .OrderBy(w => w.StoppedAt).Take(MostPerRun).Select(w => new { w.OwnerId, w.Id }).ToListAsync(cancellationToken);
        // One at a time, because DSQL limits how many rows a transaction can change.
        foreach (var watch in old)
        {
            await database.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
            {
                await using var transaction = await database.Database.BeginTransactionAsync(token);
                await DeleteAsync(database, watch.OwnerId, [watch.Id], token);
                await transaction.CommitAsync(token);
            }, cancellationToken);
        }
        if (old.Count > 0) logger.LogInformation("Deleted {Watches} watches stopped over {Days} days ago", old.Count, KeptFor.Days);
    }

    /// <summary>
    /// Deletes one person's watches and everything only they use. Listings and their prices stay, because they're shared.
    /// Call it in a transaction.
    /// </summary>
    public static async Task DeleteAsync(PounceContext database, Guid owner, IReadOnlyCollection<Guid> watches, CancellationToken cancellationToken)
    {
        var alerts = database.Alerts.Where(a => a.OwnerId == owner && a.WatchId != null && watches.Contains(a.WatchId.Value));
        await database.NotificationDeliveries.Where(d => d.OwnerId == owner && alerts.Any(a => a.Id == d.AlertId)).ExecuteDeleteAsync(cancellationToken);
        await alerts.ExecuteDeleteAsync(cancellationToken);
        await database.WatchListings.Where(l => l.OwnerId == owner && watches.Contains(l.WatchId)).ExecuteDeleteAsync(cancellationToken);
        await database.WatchPauses.Where(p => p.OwnerId == owner && watches.Contains(p.WatchId)).ExecuteDeleteAsync(cancellationToken);
        await database.WatchDestinations.Where(c => c.OwnerId == owner && watches.Contains(c.WatchId)).ExecuteDeleteAsync(cancellationToken);
        await database.ProductWatches.Where(w => w.OwnerId == owner && watches.Contains(w.Id)).ExecuteDeleteAsync(cancellationToken);
    }
}
