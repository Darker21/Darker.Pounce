using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;
using Pounce.Core.Users;

namespace Pounce.Api.Products;

public static class StopProductWatch
{
    private static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(60);

    public static void MapStopProductWatch(this IEndpointRouteBuilder app)
    {
        app.MapDelete("/api/product-watches/{id:guid}", StopAsync);
        app.MapPost("/api/product-watches/{id:guid}/undo-stop", UndoAsync);
    }

    /// <summary>Stopping twice keeps the first time, so it can't be used to get longer to undo.</summary>
    private static async Task<IResult> StopAsync(
        Guid id, ICurrentUser user, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var now = clock.GetUtcNow();
        await Mine(database, id, user).Where(watch => watch.StoppedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(watch => watch.StoppedAt, now), cancellationToken);
        return await Mine(database, id, user).AnyAsync(cancellationToken) ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> UndoAsync(
        Guid id, ICurrentUser user, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var earliest = clock.GetUtcNow() - UndoTime;
        await Mine(database, id, user).Where(watch => watch.StoppedAt >= earliest)
            .ExecuteUpdateAsync(set => set.SetProperty(watch => watch.StoppedAt, (DateTimeOffset?)null), cancellationToken);
        // It's gone if they've added the same product again since.
        var watches = await Mine(database, id, user).Select(watch => new { watch.StoppedAt }).ToListAsync(cancellationToken);
        return watches switch
        {
            [] => Results.NotFound(),
            [{ StoppedAt: null }] => Results.NoContent(),
            _ => Results.Problem("It's too late to undo this", statusCode: StatusCodes.Status409Conflict),
        };
    }

    /// <summary>Someone else's watch looks exactly like one that doesn't exist.</summary>
    internal static IQueryable<ProductWatch> Mine(PounceContext database, Guid id, ICurrentUser user) =>
        database.ProductWatches.Where(watch => watch.Id == id && database.Users.Any(u => u.Id == watch.OwnerId && u.LoginId == user.LoginId));
}
