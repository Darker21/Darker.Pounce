using Pounce.Core.Sources;

namespace Pounce.Tests.Sources;

/// <summary>A source that answers however a test asks it to. It never contacts anything.</summary>
public sealed class FakePriceSource(string key, Func<ListingRef, CancellationToken, Task<PriceResult>> answer) : IPriceReader
{
    public FakePriceSource(string key, PriceResult answer) : this(key, (_, _) => Task.FromResult(answer)) { }

    public string Key => key;
    public int? MonthlyRequests { get; init; }
    public decimal CostPerRequest { get; init; }
    public int FreeRequests { get; init; }
    public int BillingDay { get; init; } = 1;
    public List<ListingRef> Asked { get; } = [];

    public Task<PriceResult> GetPriceAsync(ListingRef listing, CancellationToken cancellationToken)
    {
        // Two rounds can ask at once, and a list loses entries if both add to it together.
        lock (Asked) Asked.Add(listing);
        return answer(listing, cancellationToken);
    }
}
