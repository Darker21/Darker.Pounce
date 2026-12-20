using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;
using Pounce.Core.Users;

namespace Pounce.Api.Alerts;

/// <param name="Unread">Counts every unread alert, not only the latest.</param>
public sealed record AlertList(int Unread, IReadOnlyList<AlertSummary> Latest);

/// <param name="WatchId">Null for an Owner's alert, which isn't about one product.</param>
/// <param name="Product">Null for an Owner's alert.</param>
/// <param name="Price">In pounds, for one item. Only price alerts have one.</param>
/// <param name="OtherShops">For a listing that's gone: how many of the product's other shops are still checked daily.</param>
public sealed record AlertSummary(
    Guid Id, [property: JsonConverter(typeof(JsonStringEnumConverter<AlertType>))] AlertType Type, Guid? WatchId, string? Product, string Shop,
    decimal? Price, bool IncludesDelivery, int OtherShops, DateTimeOffset CreatedAt, bool Read);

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

    private static async Task<AlertList> ListAsync(ICurrentUser user, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var lostBefore = clock.GetUtcNow() - Listing.MissesAllowed;
        // An alert opens its product, so it's hidden while that's stopped and comes back if they undo it.
        var alerts =
            from alert in Mine(database, user)
            from watch in database.ProductWatches.Where(w => w.Id == alert.WatchId && w.OwnerId == alert.OwnerId && w.StoppedAt == null).DefaultIfEmpty()
            where alert.WatchId == null || watch != null
            select new
            {
                alert,
                Product = watch == null ? null : watch.Name,
                // An Owner's alert is about a source, which people know by its shop.
                Shop = alert.ListingId == null
                    ? database.Shops.Where(s => s.Source == alert.Source).OrderBy(s => s.Name).Select(s => s.Name).FirstOrDefault()
                    : database.Listings.Where(l => l.Id == alert.ListingId).Select(l => l.Shop.Name).FirstOrDefault(),
            };
        var unread = await alerts.CountAsync(a => a.alert.ReadAt == null, cancellationToken);
        var latest = await alerts.OrderByDescending(a => a.alert.CreatedAt).ThenByDescending(a => a.alert.Id).Take(Latest)
            .Select(a => new AlertSummary(
                a.alert.Id, a.alert.Type, a.alert.WatchId, a.Product, a.Shop ?? a.alert.Source ?? "", a.alert.Price, a.alert.IncludesDelivery,
                a.alert.Type == AlertType.ListingGone
                    ? database.WatchListings.Count(link => link.OwnerId == a.alert.OwnerId && link.WatchId == a.alert.WatchId && link.ListingId != a.alert.ListingId
                        && database.Listings.Any(l => l.Id == link.ListingId && l.Shop.Enabled && (l.NotFoundSince == null || l.NotFoundSince > lostBefore)))
                    : 0,
                a.alert.CreatedAt, a.alert.ReadAt != null))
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

    /// <summary>Their own, and if they're an Owner, the ones for every Owner.</summary>
    private static IQueryable<Alert> Mine(PounceContext database, ICurrentUser user)
    {
        var owner = user.Role >= Role.Owner;
        return database.Alerts.Where(alert => database.Users.Any(u => u.Id == alert.OwnerId && u.LoginId == user.LoginId) || (owner && alert.OwnerId == null));
    }
}
