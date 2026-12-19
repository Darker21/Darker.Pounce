using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;
using Pounce.Core.Sources;

namespace Pounce.Api.Products;

public sealed record SearchRequest(string? Query);

/// <param name="Problem">What to tell the person if this shop couldn't be searched.</param>
public sealed record ShopResults(Guid ShopId, string Shop, string? Problem, IEnumerable<Match> Matches);

/// <param name="ExternalId">The product's ID within its shop.</param>
public sealed record Match(string ExternalId, string Title, decimal? Price, Uri? Address);

public static class ProductSearch
{
    public static void MapProductSearch(this IEndpointRouteBuilder app) => app.MapPost("/api/products/search", SearchAsync);

    /// <summary>Every shop searched uses one of its source's monthly requests, so check the text before asking.</summary>
    private static async Task<IResult> SearchAsync(
        SearchRequest request, IPriceSources sources, IPounceDatabase databases, CancellationToken cancellationToken)
    {
        var query = request.Query?.Trim() ?? "";
        if (query.Length is < 3 or > 200)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["query"] = ["Enter between 3 and 200 characters"] });

        await using var database = await databases.ConnectAsync(cancellationToken);
        var shops = await database.Shops.AsNoTracking()
            .Where(shop => shop.Enabled && sources.Searchable.Contains(shop.Source)).OrderBy(shop => shop.Name).ToListAsync(cancellationToken);
        var results = new List<ShopResults>();
        foreach (var shop in shops)
        {
            var (found, problem) = await sources.SearchAsync(shop.Source, new ProductQuery(query), new ShopRef(shop.ExternalId), cancellationToken);
            results.Add(new ShopResults(shop.Id, shop.Name, problem,
                found.Select(match => new Match(match.Listing.ExternalId, match.Title, match.Price, match.Address))));
        }
        return Results.Ok(results);
    }
}
