namespace Pounce.Core.Sources;

/// <summary>Somewhere prices come from, such as Canopy or manual entry. One source can cover many shops.</summary>
public interface IPriceSource
{
    /// <summary>Saved with every listing, so never change it.</summary>
    string Key { get; }

    /// <summary>The most requests to make in a calendar month. Null means there's no limit.</summary>
    int? MonthlyRequests { get; }

    /// <summary>The most one request can cost, in pounds and to four decimal places. Zero means it's free.</summary>
    decimal CostPerRequest { get; }
}

/// <summary>A source that can look for products. Some can't, such as manual entry.</summary>
public interface IProductSearch : IPriceSource
{
    Task<IReadOnlyList<ListingCandidate>> SearchAsync(
        ProductQuery query, IReadOnlyCollection<ShopRef> shops, CancellationToken cancellationToken);
}

/// <summary>A source that can read the price of a listing someone has already confirmed.</summary>
public interface IPriceReader : IPriceSource
{
    Task<PriceResult> GetPriceAsync(ListingRef listing, CancellationToken cancellationToken);
}

/// <param name="ExternalId">The shop's ID within its source.</param>
public sealed record ShopRef(string ExternalId);

/// <param name="ExternalId">The product's ID within its shop, such as an Amazon ASIN.</param>
public sealed record ListingRef(ShopRef Shop, string ExternalId);

/// <summary>What to look for. A barcode or part number finds the right product more often than a name.</summary>
public sealed record ProductQuery(string Name, string? Barcode = null, string? PartNumber = null);

/// <summary>A possible match. Someone must confirm it before its price is watched.</summary>
public sealed record ListingCandidate(
    ListingRef Listing, string Title, Uri? Address = null, string? Barcode = null, string? PartNumber = null);
