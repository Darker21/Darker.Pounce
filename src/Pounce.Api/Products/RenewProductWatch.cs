using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;
using Pounce.Core.Users;

namespace Pounce.Api.Products;

public static class RenewProductWatch
{
    public static void MapRenewProductWatch(this IEndpointRouteBuilder app) => app.MapPost("/api/product-watches/{id:guid}/renew", RenewAsync);

    /// <summary>Starts the full length again from now, whether or not it's expired. Renewing twice is harmless.</summary>
    private static async Task<IResult> RenewAsync(
        Guid id, ICurrentUser user, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var now = clock.GetUtcNow();
        // DSQL refuses writes that clash, sometimes only at the end, so the whole transaction is tried again.
        var renewed = await database.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            await using var transaction = await database.Database.BeginTransactionAsync(token);
            var mine = StopProductWatch.Mine(database, id, user).Where(watch => watch.StoppedAt == null);
            if (await mine.AsNoTracking().SingleOrDefaultAsync(token) is not { } watch) return false;
            if (watch.ExpiresAt <= now)
            {
                await database.Database.ExecuteSqlAsync($"""
                    INSERT INTO pounce.watch_pause (owner_id, watch_id, paused_at, resumed_at) VALUES ({watch.OwnerId}, {watch.Id}, {watch.ExpiresAt}, {now})
                    ON CONFLICT (watch_id, paused_at) DO NOTHING
                    """, token);
            }
            await mine.ExecuteUpdateAsync(set => set.SetProperty(w => w.ExpiresAt, now + ProductWatch.Length), token);
            await transaction.CommitAsync(token);
            return true;
        }, cancellationToken);
        return renewed ? Results.NoContent() : Results.NotFound();
    }
}
