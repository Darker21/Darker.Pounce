using Pounce.Core.Data;

namespace Pounce.Core.Prices;

/// <summary>What one item costs when you buy a single pack. Show this price and compare it with targets, so both always agree.</summary>
/// <param name="Amount">Rounded to the nearest penny.</param>
/// <param name="IncludesDelivery">False when the delivery cost isn't known. Say so wherever the price is shown.</param>
public sealed record ItemPrice(decimal Amount, string Currency, bool IncludesDelivery)
{
    /// <param name="packSize">How many items the listing contains. Each person sets their own.</param>
    public static ItemPrice Of(PricePoint price, int packSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(packSize, 1);
        // Delivery is paid once for the whole pack, so add it before sharing the cost out.
        var total = price.Price + (price.Delivery ?? 0);
        return new ItemPrice(decimal.Round(total / packSize, 2, MidpointRounding.AwayFromZero), price.Currency, price.Delivery is not null);
    }
}
