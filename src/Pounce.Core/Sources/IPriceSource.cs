namespace Pounce.Core.Sources;

/// <summary>Somewhere prices come from, such as Canopy or manual entry. One source can cover many shops.</summary>
public interface IPriceSource
{
    /// <summary>Saved with every listing, so never change it.</summary>
    string Key { get; }

    /// <summary>What people see.</summary>
    string Name => Key;

    /// <summary>The most requests to make in a billing period, including free ones. Null means there's no limit.</summary>
    int? MonthlyRequests { get; }

    /// <summary>The most one request can cost once any free ones are used, in pounds and to four decimal places. Zero means it's always free.</summary>
    decimal CostPerRequest { get; }

    /// <summary>How many requests are free in each billing period.</summary>
    int FreeRequests => 0;

    /// <summary>The day of the month its billing period starts. A shorter month uses its last day instead.</summary>
    int BillingDay => 1;

    /// <summary>The product's page at the shop, worked out without a request. Null if it can't be.</summary>
    Uri? AddressOf(ListingRef listing) => null;
}

/// <summary>A source that can look for products. Some can't, such as manual entry.</summary>
public interface IProductSearch : IPriceSource
{
    /// <summary>Looks in one shop, using one request.</summary>
    Task<IReadOnlyList<ListingCandidate>> SearchAsync(ProductQuery query, ShopRef shop, CancellationToken cancellationToken);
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
    ListingRef Listing, string Title, decimal? Price = null, Uri? Address = null, string? Barcode = null, string? PartNumber = null);
