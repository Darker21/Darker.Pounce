using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;
using Pounce.Core.Prices;
using Pounce.Core.Sources;
using Pounce.Core.Users;

namespace Pounce.Api.Products;

/// <param name="History">The best price on each day there was one, oldest first.</param>
public sealed record WatchDetails(WatchSummary Summary, IReadOnlyList<DayPrice> History, IReadOnlyList<ShopPrice> Shops, DateTimeOffset ExpiresAt);

/// <param name="Day">In UTC, like billing periods.</param>
public sealed record DayPrice(DateOnly Day, decimal Amount, bool IncludesDelivery);

/// <param name="Reference">The product's ID at that shop, because a shop can be there twice.</param>
/// <param name="Price">The newest one, however old. Null if there hasn't been one since they started watching.</param>
public sealed record ShopPrice(string Shop, string Reference, ItemPrice? Price, DateTimeOffset? CheckedAt, bool NoLongerFound, Uri? Address);

public static class ShowProductWatch
{
    /// <summary>More than a listing checked twice a day needs for the longest watch, which is 180 days.</summary>
    private const int MostPrices = 400;

    public static void MapShowProductWatch(this IEndpointRouteBuilder app) => app.MapGet("/api/product-watches/{id:guid}", ShowAsync);

    /// <summary>Someone else's watch looks exactly like one that doesn't exist.</summary>
    private static async Task<IResult> ShowAsync(
        Guid id, ICurrentUser user, IPriceSources sources, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var listings = await ListProductWatches.Rows(database, user, MostPrices, id).ToListAsync(cancellationToken);
        if (listings.Count == 0) return Results.NotFound();

        var paused = await ListProductWatches.PausedAsync(database, sources, cancellationToken);
        var now = clock.GetUtcNow();
        var shops = listings
            .Select(listing => new ShopPrice(
                listing.Shop.Name, listing.ExternalId, listing.Prices is [var newest, ..] ? ItemPrice.Of(newest, listing.PackSize) : null,
                listing.Prices.FirstOrDefault()?.CheckedAt, listing.IsLost(now),
                sources.AddressOf(listing.Shop.Source, new ListingRef(new ShopRef(listing.Shop.ExternalId), listing.ExternalId))))
            .OrderBy(shop => shop.Price is null).ThenBy(shop => shop.Price?.Amount).ThenBy(shop => shop.Shop).ThenBy(shop => shop.Reference);
        return Results.Ok(new WatchDetails(ListProductWatches.Summarise(listings, paused, now), [.. History(listings)], [.. shops], listings[0].Watch.ExpiresAt));
    }

    private static IEnumerable<DayPrice> History(List<ListProductWatches.Row> listings) =>
        from day in listings.SelectMany(listing => listing.Prices).Select(Day).Distinct().Order()
        // A shop that missed one day keeps its price from the day before, so a missed check doesn't look like a price change.
        let best = listings
            .Select(listing => (listing.PackSize, Price: listing.Prices.Find(price => Day(price) <= day)))
            .Where(listing => listing.Price is not null && Day(listing.Price) >= day.AddDays(-1))
            .Select(listing => ItemPrice.Of(listing.Price!, listing.PackSize))
            .MinBy(price => price.Amount)
        select new DayPrice(day, best.Amount, best.IncludesDelivery);

    private static DateOnly Day(PricePoint price) => DateOnly.FromDateTime(price.CheckedAt.UtcDateTime);
}
