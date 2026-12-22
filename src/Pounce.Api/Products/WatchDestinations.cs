using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;
using Pounce.Core.Users;

namespace Pounce.Api.Products;

/// <param name="DestinationIds">Null means the person's defaults. Empty means only the bell.</param>
public sealed record WatchDestinationChoice(IReadOnlyList<Guid>? DestinationIds);

public static class WatchDestinations
{
    public static void MapWatchDestinations(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/product-watches/{id:guid}/alert-destinations", ShowAsync);
        app.MapPut("/api/product-watches/{id:guid}/alert-destinations", ChooseAsync);
    }

    private static async Task<IResult> ShowAsync(Guid id, ICurrentUser user, IPounceDatabase databases, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        if (await Mine(database, id, user).AsNoTracking().SingleOrDefaultAsync(cancellationToken) is not { } watch) return Results.NotFound();
        var chosen = await database.WatchDestinations.Where(c => c.OwnerId == watch.OwnerId && c.WatchId == id)
            .Select(c => c.DestinationId).ToListAsync(cancellationToken);
        var connected = await database.NotificationDestinations.Where(d => d.OwnerId == watch.OwnerId && d.Enabled)
            .Select(d => d.Id).ToListAsync(cancellationToken);
        return Results.Ok(new WatchDestinationChoice(WatchDestination.Choices(watch.OwnDestinations, chosen, connected)));
    }

    private static async Task<IResult> ChooseAsync(
        Guid id, WatchDestinationChoice choice, ICurrentUser user, IPounceDatabase databases, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var wanted = choice.DestinationIds?.Distinct().ToList();
        // DSQL refuses writes that clash, sometimes only at the end, so the whole transaction is tried again.
        return await database.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            database.ChangeTracker.Clear();
            await using var transaction = await database.Database.BeginTransactionAsync(token);
            if (await Mine(database, id, user).AsNoTracking().SingleOrDefaultAsync(token) is not { } watch) return Results.NotFound();
            // Someone else's destination gets the same answer as one that doesn't exist.
            if (wanted is { Count: > 0 }
                && await database.NotificationDestinations.CountAsync(d => d.OwnerId == watch.OwnerId && d.Enabled && wanted.Contains(d.Id), token) != wanted.Count)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["destinationIds"] = ["One of these isn’t connected any more. Choose again"] });

            await Mine(database, id, user).ExecuteUpdateAsync(set => set.SetProperty(w => w.OwnDestinations, wanted != null), token);
            await database.WatchDestinations.Where(c => c.OwnerId == watch.OwnerId && c.WatchId == id).ExecuteDeleteAsync(token);
            database.AddRange((wanted ?? []).Select(d => new WatchDestination { OwnerId = watch.OwnerId, WatchId = id, DestinationId = d }));
            await database.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return Results.NoContent();
        }, cancellationToken);
    }

    private static IQueryable<ProductWatch> Mine(PounceContext database, Guid id, ICurrentUser user) =>
        StopProductWatch.Mine(database, id, user).Where(watch => watch.StoppedAt == null);
}
