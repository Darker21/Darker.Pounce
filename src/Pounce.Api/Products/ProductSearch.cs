using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;
using Pounce.Core.Sources;
using Pounce.Core.Users;

namespace Pounce.Api.Products;

public sealed record SearchRequest(string? Query);

/// <param name="Problem">What to tell the person if this shop couldn't be searched.</param>
public sealed record ShopResults(Guid ShopId, string Shop, string? Problem, IEnumerable<Match> Matches);

/// <param name="ExternalId">The product's ID within its shop.</param>
/// <param name="Watched">This person's own watch on it, if they have one.</param>
public sealed record Match(string ExternalId, string Title, decimal? Price, Uri? Address, WatchedAs? Watched = null);

public sealed record WatchedAs(Guid Id, string Name, bool Expired = false);

public static class ProductSearch
{
    public static void MapProductSearch(this IEndpointRouteBuilder app) => app.MapPost("/api/products/search", SearchAsync);

    /// <summary>Every shop searched uses one of its source's monthly requests, so check the text before asking.</summary>
    private static async Task<IResult> SearchAsync(
        SearchRequest request, ICurrentUser user, IPriceSources sources, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken)
    {
        var query = request.Query?.Trim() ?? "";
        if (query.Length is < 3 or > 200)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["query"] = ["Enter between 3 and 200 characters"] });

        await using var database = await databases.ConnectAsync(cancellationToken);
        var shops = await database.Shops.AsNoTracking()
            .Where(shop => shop.Enabled && sources.Searchable.Contains(shop.Source)).OrderBy(shop => shop.Name).ToListAsync(cancellationToken);
        // Read before searching, so a problem here doesn't waste a request. Only ever their own: anyone else's stays secret.
        var now = clock.GetUtcNow();
        var watched = await (
            from owner in database.Users
            where owner.LoginId == user.LoginId
            join watch in database.ProductWatches.Where(w => w.StoppedAt == null) on owner.Id equals watch.OwnerId
            join link in database.WatchListings on new { WatchId = watch.Id, watch.OwnerId } equals new { link.WatchId, link.OwnerId }
            join listing in database.Listings on link.ListingId equals listing.Id
            select new { listing.ShopId, listing.ExternalId, Watch = new WatchedAs(watch.Id, watch.Name, watch.ExpiresAt <= now) })
            .ToDictionaryAsync(l => (l.ShopId, l.ExternalId), l => l.Watch, cancellationToken);
        var results = new List<ShopResults>();
        foreach (var shop in shops)
        {
            var (found, problem) = await sources.SearchAsync(shop.Source, new ProductQuery(query), new ShopRef(shop.ExternalId), cancellationToken);
            results.Add(new ShopResults(shop.Id, shop.Name, problem,
                found.Select(match => new Match(
                    match.Listing.ExternalId, match.Title, match.Price, match.Address, watched.GetValueOrDefault((shop.Id, match.Listing.ExternalId))))));
        }
        return Results.Ok(results);
    }
}
