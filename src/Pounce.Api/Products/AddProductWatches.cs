using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;
using Pounce.Core.Sources;
using Pounce.Core.Users;

namespace Pounce.Api.Products;

/// <param name="RequestId">Stops the same request being saved twice, such as when its answer was lost on the way back.</param>
public sealed record CreateProductWatchesRequest(Guid RequestId, IReadOnlyList<ProductWatchRequest?>? Products);

/// <param name="ClientId">Links a problem to the row it came from.</param>
public sealed record ProductWatchRequest(Guid ClientId, string? Name, decimal TargetPrice, IReadOnlyList<ConfirmedListing?>? Listings);

/// <param name="ExternalId">The product's ID within its shop.</param>
public sealed record ConfirmedListing(Guid ShopId, string? ExternalId);

public static class AddProductWatches
{
    public const int MostProducts = 25;
    private const int MostListings = 20;
    private const decimal HighestPrice = 100_000;

    public static void MapAddProductWatches(this IEndpointRouteBuilder app) => app.MapPost("/api/product-watches", AddAsync);

    /// <summary>Saves everything or nothing. Problems are listed under the product's client ID.</summary>
    private static async Task<IResult> AddAsync(
        CreateProductWatchesRequest request, ICurrentUser user, IPriceSources sources, IPounceDatabase databases, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (Check(request) is { Count: > 0 } mistakes) return Results.ValidationProblem(mistakes);
        var products = request.Products!.Select(product => new Wanted(
            product!.ClientId, product.Name!.Trim(), product.TargetPrice, [.. product.Listings!.Select(l => (l!.ShopId, l.ExternalId!)).Distinct()])).ToList();

        await using var database = await databases.ConnectAsync(cancellationToken);
        // DSQL refuses writes that clash, sometimes only at the end, so the whole transaction is tried again.
        var problems = await database.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            database.ChangeTracker.Clear();
            await using var transaction = await database.Database.BeginTransactionAsync(token);
            var found = await SaveAsync(database, request.RequestId, products, user.LoginId, sources, clock.GetUtcNow(), token);
            if (found.Count == 0) await transaction.CommitAsync(token);
            return found;
        }, cancellationToken);
        return problems.Count > 0 ? Results.ValidationProblem(problems) : Results.NoContent();
    }

    private sealed record Wanted(Guid ClientId, string Name, decimal TargetPrice, List<(Guid ShopId, string ExternalId)> Listings);

    private static async Task<Dictionary<string, string[]>> SaveAsync(
        PounceContext database, Guid requestId, List<Wanted> products, string loginId, IPriceSources sources, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var added = await database.Database.ExecuteSqlAsync(
            $"INSERT INTO pounce.\"user\" (id, login_id) VALUES ({Guid.CreateVersion7()}, {loginId}) ON CONFLICT (login_id) DO NOTHING", cancellationToken);
        var owner = await database.Users.Where(u => u.LoginId == loginId).Select(u => u.Id).SingleAsync(cancellationToken);
        // Everyone is emailed until they choose otherwise.
        if (added == 1)
        {
            database.NotificationDestinations.Add(new NotificationDestination { OwnerId = owner, Type = ChannelType.Email, Name = "Email", IsDefault = true, CreatedAt = now });
            await database.SaveChangesAsync(cancellationToken);
        }
        // Changes no row if this request is already saved, so there's nothing left to do.
        if (await database.Database.ExecuteSqlAsync($"""
            INSERT INTO pounce.watch_request (owner_id, request_id, created_at) VALUES ({owner}, {requestId}, {now}) ON CONFLICT (owner_id, request_id) DO NOTHING
            """, cancellationToken) == 0) return [];

        var shopIds = products.SelectMany(p => p.Listings).Select(l => l.ShopId).Distinct().ToList();
        var shops = await database.Shops.AsNoTracking()
            .Where(shop => shopIds.Contains(shop.Id) && shop.Enabled && sources.Searchable.Contains(shop.Source))
            .ToDictionaryAsync(shop => shop.Id, cancellationToken);
        var closed = products.Where(p => p.Listings.Any(l => !shops.ContainsKey(l.ShopId)))
            .ToDictionary(p => p.ClientId.ToString(), _ => new[] { "This shop isn’t available any more. Choose another match" });
        if (closed.Count > 0) return closed;

        foreach (var (shopId, externalId) in products.SelectMany(p => p.Listings))
        {
            // Someone else may already watch it, so it's shared. Starting its checks here means the next round reads its price.
            await database.Database.ExecuteSqlAsync($"""
                INSERT INTO pounce.listing AS l (id, shop_id, source, external_id, next_check_at)
                VALUES ({Guid.CreateVersion7()}, {shopId}, {shops[shopId].Source}, {externalId}, {now})
                ON CONFLICT (source, shop_id, external_id) DO UPDATE SET next_check_at = {now} WHERE l.next_check_at IS NULL
                """, cancellationToken);
        }
        var externalIds = products.SelectMany(p => p.Listings).Select(l => l.ExternalId).Distinct().ToList();
        var listings = await database.Listings.AsNoTracking()
            .Where(l => shopIds.Contains(l.ShopId) && externalIds.Contains(l.ExternalId))
            .ToDictionaryAsync(l => (l.ShopId, l.ExternalId), l => l.Id, cancellationToken);

        // Only ever this person's own watches. Saying anything about someone else's would reveal it.
        var listingIds = listings.Values.ToList();
        var watched = await database.WatchListings.Where(l => l.OwnerId == owner && listingIds.Contains(l.ListingId))
            .Join(database.ProductWatches.Where(w => w.OwnerId == owner && w.StoppedAt == null), l => l.WatchId, w => w.Id, (l, w) => new { l.ListingId, w.Name, w.ExpiresAt })
            .ToDictionaryAsync(
                l => l.ListingId,
                l => l.ExpiresAt > now ? $"You already watch this as “{l.Name}”" : $"“{l.Name}” in your watch list is the same, but it’s expired. Renew that one instead",
                cancellationToken);
        var repeated = products
            .Select(p => (p.ClientId, Problem: p.Listings.Select(l => watched.GetValueOrDefault(listings[l])).FirstOrDefault(problem => problem is not null)))
            .Where(p => p.Problem is not null)
            .ToDictionary(p => p.ClientId.ToString(), p => new[] { p.Problem! });
        if (repeated.Count > 0) return repeated;

        // Watching something again replaces the watch they stopped, because a person can only have each listing once.
        var replaced = await database.ProductWatches
            .Where(w => w.OwnerId == owner && w.StoppedAt != null
                && database.WatchListings.Any(l => l.OwnerId == owner && l.WatchId == w.Id && listingIds.Contains(l.ListingId)))
            .Select(w => w.Id).ToListAsync(cancellationToken);
        await database.WatchListings.Where(l => l.OwnerId == owner && replaced.Contains(l.WatchId)).ExecuteDeleteAsync(cancellationToken);
        await database.WatchPauses.Where(p => p.OwnerId == owner && replaced.Contains(p.WatchId)).ExecuteDeleteAsync(cancellationToken);
        await database.Alerts.Where(a => a.OwnerId == owner && a.WatchId != null && replaced.Contains(a.WatchId.Value)).ExecuteDeleteAsync(cancellationToken);
        await database.ProductWatches.Where(w => w.OwnerId == owner && replaced.Contains(w.Id)).ExecuteDeleteAsync(cancellationToken);

        foreach (var product in products)
        {
            var watch = new ProductWatch
            {
                OwnerId = owner,
                Name = product.Name,
                TargetPrice = product.TargetPrice,
                CreatedAt = now,
                ExpiresAt = now + ProductWatch.Length,
            };
            database.Add(watch);
            database.AddRange(product.Listings.Select(l => new WatchListing { OwnerId = owner, WatchId = watch.Id, ListingId = listings[l] }));
        }
        await database.SaveChangesAsync(cancellationToken);
        return [];
    }

    /// <summary>
    /// Everything that can be checked without the database. A made-up listing ID gets through, because asking its
    /// source would use a request. Its first check finds out.
    /// </summary>
    private static Dictionary<string, string[]> Check(CreateProductWatchesRequest request)
    {
        if (request.RequestId == Guid.Empty) return new() { ["requestId"] = ["Send a request ID"] };
        if (request.Products is not { Count: > 0 and <= MostProducts } products || products.Contains(null))
            return new() { ["products"] = [$"Add between 1 and {MostProducts} products at a time"] };
        if (products.DistinctBy(p => p!.ClientId).Count() != products.Count)
            return new() { ["products"] = ["Give each product its own client ID"] };

        var problems = new Dictionary<string, string[]>();
        var seen = new Dictionary<(Guid, string), string>();
        foreach (var product in products.Select(p => p!))
        {
            var found = new List<string>();
            if (product.Name?.Trim().Length is not (> 0 and <= 200)) found.Add("Enter a name of up to 200 characters");
            if (product.TargetPrice is <= 0 or > HighestPrice || decimal.Round(product.TargetPrice, 2) != product.TargetPrice)
                found.Add("Enter a target price above £0 and up to £100,000, in pounds and pence");
            if (product.Listings is not { Count: > 0 and <= MostListings } listings || !listings.All(IsListing))
            {
                found.Add($"Choose between 1 and {MostListings} matches");
            }
            else
            {
                foreach (var key in listings.Select(l => (l!.ShopId, l.ExternalId!)).Distinct())
                {
                    if (!seen.TryAdd(key, product.Name ?? "")) found.Add($"This has the same match as “{seen[key]}”");
                }
            }
            if (found.Count > 0) problems[product.ClientId.ToString()] = [.. found.Distinct()];
        }
        return problems;
    }

    private static bool IsListing(ConfirmedListing? listing) =>
        listing?.ExternalId is { Length: > 0 and <= 64 } id && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}
