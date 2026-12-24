using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;
using Pounce.Core.Prices;
using Pounce.Core.Sources;
using Pounce.Core.Users;

namespace Pounce.Api.Products;

/// <param name="Shop">Where the best price is, or every shop being watched if there's no price yet.</param>
/// <param name="Change">How the best price differs from the check before. Null if they can't be compared.</param>
public sealed record WatchSummary(Guid Id, string Name, string Shop, decimal TargetPrice, ItemPrice? BestPrice, decimal? Change, WatchStatus Status);

[JsonConverter(typeof(JsonStringEnumConverter<WatchStatus>))]
public enum WatchStatus
{
    Waiting,

    /// <summary>At or below it.</summary>
    BelowTarget,

    /// <summary>No shop has given a price lately. It could be a limit or a failure, because the reason isn't stored.</summary>
    ChecksDelayed,

    /// <summary>An Owner has paused paid checks, and this product needs them.</summary>
    ChecksPaused,

    NoLongerFound,

    /// <summary>It isn't checked until it's renewed.</summary>
    Expired,
}

public static class ListProductWatches
{
    public static void MapListProductWatches(this IEndpointRouteBuilder app) => app.MapGet("/api/product-watches", ListAsync);

    private static async Task<IResult> ListAsync(
        ICurrentUser user, IPriceSources sources, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        // Two are enough to show what changed.
        var rows = await Rows(database, user, prices: 2).ToListAsync(cancellationToken);
        var paused = await PausedAsync(database, sources, cancellationToken);
        var now = clock.GetUtcNow();
        return Results.Ok(rows.GroupBy(row => row.Watch.Id).Select(watch => Summarise([.. watch], paused, now)).OrderBy(watch => watch.Name));
    }

    /// <returns>The keys of the sources that aren't being checked.</returns>
    internal static async Task<HashSet<string>> PausedAsync(PounceContext database, IPriceSources sources, CancellationToken cancellationToken) =>
        (await Budget.ReadAsync(database, cancellationToken)).Paused ? [.. sources.Paid.Select(source => source.Key)] : [];

    /// <summary>Everything this person is watching, with one row for each listing.</summary>
    /// <param name="prices">The most prices to read for each listing.</param>
    internal static IQueryable<Row> Rows(PounceContext database, ICurrentUser user, int prices, Guid? onlyWatch = null) =>
        (
            from owner in database.Users
            where owner.LoginId == user.LoginId
            join watch in database.ProductWatches.Where(w => w.StoppedAt == null && (onlyWatch == null || w.Id == onlyWatch)) on owner.Id equals watch.OwnerId
            join link in database.WatchListings on new { WatchId = watch.Id, watch.OwnerId } equals new { link.WatchId, link.OwnerId }
            join listing in database.Listings on link.ListingId equals listing.Id
            select new Row(
                watch, listing.Shop, listing.ExternalId, link.PackSize, listing.NotFoundSince,
                database.WatchPauses.Where(p => p.OwnerId == watch.OwnerId && p.WatchId == watch.Id).Max(p => (DateTimeOffset?)p.ResumedAt) ?? watch.CreatedAt,
                // Prices from before they started, after it expired or between expiring and renewing would show that someone else was watching.
                database.PricePoints.Where(p => p.ListingId == listing.Id && p.CheckedAt >= watch.CreatedAt && p.CheckedAt < watch.ExpiresAt
                    && !database.WatchPauses.Any(pause => pause.OwnerId == watch.OwnerId && pause.WatchId == watch.Id
                        && p.CheckedAt >= pause.PausedAt && p.CheckedAt < pause.ResumedAt))
                    .OrderByDescending(p => p.CheckedAt).Take(prices).ToList()))
            .AsNoTracking();

    /// <param name="Since">When they started watching, or last renewed after it expired.</param>
    /// <param name="Prices">Newest first.</param>
    internal sealed record Row(
        ProductWatch Watch, Shop Shop, string ExternalId, int PackSize, DateTimeOffset? NotFoundSince, DateTimeOffset Since, List<PricePoint> Prices)
    {
        public bool IsLost(DateTimeOffset now) => Watch.ExpiresAt > now && now - Later(NotFoundSince, Since) >= Listing.MissesAllowed;
    }

    internal static WatchSummary Summarise(List<Row> listings, HashSet<string> paused, DateTimeOffset now)
    {
        var watch = listings[0].Watch;
        var priced = listings.Where(listing => listing.Prices.Count > 0).ToList();
        var current = priced.Where(listing => now - listing.Prices[0].CheckedAt < PricePoint.Lasts).ToList();
        // An old price could be lower than any you'd find today, so it's only used when there's nothing newer.
        // shortcut: ignores stock, because no source reports it yet. Leave out what's sold out when one does.
        var compared = current.Count > 0 ? current : priced;
        var best = compared.MinBy(listing => Price(listing, 0).Amount);
        var price = best is null ? null : Price(best, 0);

        var status =
            watch.ExpiresAt <= now ? WatchStatus.Expired
            : current.Count > 0 && price!.Amount <= watch.TargetPrice ? WatchStatus.BelowTarget
            : current.Count == 0 && listings.All(listing => listing.IsLost(now)) ? WatchStatus.NoLongerFound
            : listings.Exists(listing => paused.Contains(listing.Shop.Source)) ? WatchStatus.ChecksPaused
            : current.Count > 0 ? WatchStatus.Waiting
            : now - listings[0].Since >= PricePoint.Lasts ? WatchStatus.ChecksDelayed
            : WatchStatus.Waiting;
        return new WatchSummary(
            watch.Id, watch.Name, best?.Shop.Name ?? string.Join(", ", listings.Select(listing => listing.Shop.Name).Distinct().Order()),
            watch.TargetPrice, price, Change(compared, price), status);
    }

    private static ItemPrice Price(Row listing, int age) => ItemPrice.Of(listing.Prices[age], listing.PackSize);

    private static decimal? Change(List<Row> compared, ItemPrice? price)
    {
        // A shop with one price would look like a rise or fall just by being new.
        if (price is null || compared.Any(listing => listing.Prices.Count < 2)) return null;
        var before = compared.Select(listing => Price(listing, 1)).MinBy(earlier => earlier.Amount)!;
        // Finding out the delivery cost isn't a change in price.
        return before.IncludesDelivery == price.IncludesDelivery ? price.Amount - before.Amount : null;
    }

    /// <summary>Counts misses from when they started watching, so it doesn't show that someone else already was.</summary>
    private static DateTimeOffset? Later(DateTimeOffset? notFoundSince, DateTimeOffset started) => notFoundSince < started ? started : notFoundSince;
}
