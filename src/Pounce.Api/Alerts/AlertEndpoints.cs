using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;
using Pounce.Core.Users;

namespace Pounce.Api.Alerts;

/// <param name="Unread">Counts every unread alert, not only the latest.</param>
public sealed record AlertList(int Unread, IReadOnlyList<AlertSummary> Latest);

/// <param name="Price">In pounds, for one item.</param>
public sealed record AlertSummary(Guid Id, Guid WatchId, string Product, string Shop, decimal Price, bool IncludesDelivery, DateTimeOffset CreatedAt, bool Read);

/// <param name="UpTo">When the newest alert they can see was made, so one that arrived since stays unread.</param>
public sealed record ReadAllAlertsRequest(DateTimeOffset UpTo);

public static class AlertEndpoints
{
    private const int Latest = 10;

    public static void MapAlerts(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/alerts", ListAsync);
        app.MapPost("/api/alerts/{id:guid}/read", ReadAsync);
        app.MapPost("/api/alerts/read-all", ReadAllAsync);
    }

    private static async Task<AlertList> ListAsync(ICurrentUser user, IPounceDatabase databases, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        // An alert opens its product, so it's hidden while that's stopped and comes back if they undo it.
        var alerts =
            from alert in Mine(database, user)
            join watch in database.ProductWatches.Where(w => w.StoppedAt == null)
                on new { alert.WatchId, alert.OwnerId } equals new { WatchId = watch.Id, watch.OwnerId }
            join listing in database.Listings on alert.ListingId equals listing.Id
            select new { alert, Product = watch.Name, Shop = listing.Shop.Name };
        var unread = await alerts.CountAsync(a => a.alert.ReadAt == null, cancellationToken);
        var latest = await alerts.OrderByDescending(a => a.alert.CreatedAt).ThenByDescending(a => a.alert.Id).Take(Latest)
            .Select(a => new AlertSummary(
                a.alert.Id, a.alert.WatchId, a.Product, a.Shop, a.alert.Price, a.alert.IncludesDelivery, a.alert.CreatedAt, a.alert.ReadAt != null))
            .ToListAsync(cancellationToken);
        return new AlertList(unread, latest);
    }

    private static async Task<IResult> ReadAsync(
        Guid id, ICurrentUser user, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var mine = Mine(database, user).Where(alert => alert.Id == id);
        await MarkAsync(mine, clock, cancellationToken);
        // Someone else's alert looks exactly like one that doesn't exist.
        return await mine.AnyAsync(cancellationToken) ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> ReadAllAsync(
        ReadAllAlertsRequest request, ICurrentUser user, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var upTo = request.UpTo.ToUniversalTime();
        await MarkAsync(Mine(database, user).Where(alert => alert.CreatedAt <= upTo), clock, cancellationToken);
        return Results.NoContent();
    }

    private static Task<int> MarkAsync(IQueryable<Alert> alerts, TimeProvider clock, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return alerts.Where(alert => alert.ReadAt == null).ExecuteUpdateAsync(set => set.SetProperty(alert => alert.ReadAt, now), cancellationToken);
    }

    private static IQueryable<Alert> Mine(PounceContext database, ICurrentUser user) =>
        database.Alerts.Where(alert => database.Users.Any(u => u.Id == alert.OwnerId && u.LoginId == user.LoginId));
}
