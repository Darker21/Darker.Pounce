using System.Net;
using System.Net.Http.Json;

namespace Pounce.Core.Sources;

/// <summary>
/// Amazon prices from Canopy. A shop's ID is its Amazon country, such as "UK", and a listing's is its ASIN.
/// It never tries a request again, because every one counts towards the monthly limit.
/// </summary>
public sealed class Canopy(HttpClient http, string apiKey) : IPriceReader
{
    public string Key => "canopy";

    /// <summary>The free plan stops here. Raise it only if pay as you go is turned on.</summary>
    public int? MonthlyRequests => 100;
    public int FreeRequests => 100;

    /// <summary>One request is $0.01, so this is slightly high on purpose.</summary>
    public decimal CostPerRequest => 0.01m;

    public async Task<PriceResult> GetPriceAsync(ListingRef listing, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://rest.canopyapi.co/api/amazon/product/offers" +
            $"?domain={Uri.EscapeDataString(listing.Shop.ExternalId)}&asin={Uri.EscapeDataString(listing.ExternalId)}");
        request.Headers.Add("API-KEY", apiKey);
        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.PaymentRequired)
            return new PriceResult.RateLimited(response.Headers.RetryAfter?.Delta);
        if (!response.IsSuccessStatusCode) return new PriceResult.Failed($"Canopy answered {(int)response.StatusCode}");

        var answer = await response.Content.ReadFromJsonAsync<Answer>(cancellationToken);
        // For an unknown product, Canopy answers normally but leaves out the list of offers.
        if (answer?.Data?.AmazonProduct?.OffersPaginated is not { } page)
        {
            return answer?.Errors is { Count: > 0 } errors && errors.All(error => error.Code != "PRODUCT_NOT_FOUND")
                ? new PriceResult.Failed("Canopy couldn't answer")
                : new PriceResult.NotFound();
        }

        // shortcut: only reads the first page, which lists the cheapest offers. Read more if a cheaper one is ever missed.
        var cheapest = (page.Offers ?? [])
            .Where(offer => offer is { ConditionIsNew: true, Price: { Currency: "GBP", Value: > 0 }, MinimumOrderQuantity: null or <= 1 })
            .Select(offer => new PriceResult.Found(
                offer.Price!.Value, offer.Price.Currency, Condition.New, DeliveryCost(offer.Delivery?.Price), Seller: offer.Seller?.Name))
            .MinBy(offer => (offer.Price + (offer.Delivery ?? 0), offer.Delivery is null));
        // The product is still listed, so this isn't "not found". Someone may sell it again tomorrow.
        return cheapest is null ? new PriceResult.Failed("Nobody is selling it new") : cheapest;
    }

    /// <summary>Canopy gives £0 even when delivery is only free "on your first order" or for Prime members, so that's unknown.</summary>
    private static decimal? DeliveryCost(Money? delivery) =>
        delivery is not { Currency: "GBP" } ? null
        : delivery.Value > 0 ? delivery.Value
        : delivery.Display is { } text && text.StartsWith("FREE", StringComparison.OrdinalIgnoreCase)
            && !text.Contains(" on ", StringComparison.OrdinalIgnoreCase) && !text.Contains("Prime", StringComparison.OrdinalIgnoreCase) ? 0
        : null;

    private sealed record Answer(Data? Data, List<Error>? Errors);
    private sealed record Error(string? Code);
    private sealed record Data(Product? AmazonProduct);
    private sealed record Product(OfferPage? OffersPaginated);
    private sealed record OfferPage(List<Offer>? Offers);
    private sealed record Offer(Money? Price, bool? ConditionIsNew, int? MinimumOrderQuantity, Delivery? Delivery, Seller? Seller);
    private sealed record Delivery(Money? Price);
    private sealed record Seller(string? Name);
    private sealed record Money(decimal Value, string Currency, string? Display);
}
