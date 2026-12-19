namespace Pounce.Core.Sources;

/// <summary>Prices people type in themselves, for shops no other source covers. It never contacts a shop.</summary>
public sealed class ManualEntry : IPriceSource
{
    public const decimal HighestPrice = 100_000;

    public string Key => "manual";
    public int? MonthlyRequests => null;
    public decimal CostPerRequest => 0;

    /// <summary>Checks a typed price and turns it into the same result every other source gives.</summary>
    /// <param name="delivery">Null if they don't know it. Zero means free.</param>
    /// <returns>The price, or what to tell the person to fix.</returns>
    public (PriceResult.Found? Price, string? Problem) Enter(
        decimal price, decimal? delivery = null, Condition condition = Condition.New, bool? inStock = null, string? seller = null)
    {
        if (price <= 0) return (null, "Enter a price above £0");
        if (delivery < 0) return (null, "Enter a delivery cost of £0 or more");
        if (price > HighestPrice || delivery > HighestPrice) return (null, "Enter an amount up to £100,000");
        if (HasPartPennies(price) || HasPartPennies(delivery ?? 0)) return (null, "Enter pounds and pence, such as 12.99");

        seller = string.IsNullOrWhiteSpace(seller) ? null : seller.Trim();
        return (new PriceResult.Found(price, "GBP", condition, delivery, inStock, seller), null);
    }

    private static bool HasPartPennies(decimal amount) => decimal.Round(amount, 2) != amount;
}
