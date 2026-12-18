namespace Pounce.Core.Sources;

public enum Condition { New, Refurbished, Used }

/// <summary>What a source said about a listing. A problem is a result, not an exception, so one shop can't stop a round.</summary>
public abstract record PriceResult
{
    private PriceResult() { }

    /// <param name="Delivery">Null means unknown, which isn't the same as free.</param>
    /// <param name="InStock">Null means unknown.</param>
    public sealed record Found(
        decimal Price, string Currency, Condition Condition, decimal? Delivery = null, bool? InStock = null, string? Seller = null)
        : PriceResult;

    /// <summary>The source works, but the listing isn't there any more.</summary>
    public sealed record NotFound : PriceResult;

    public sealed record RateLimited(TimeSpan? RetryAfter = null) : PriceResult;

    /// <param name="Reason">This is logged, so never include an address, key or anything the source sent back.</param>
    public sealed record Failed(string Reason) : PriceResult;
}
