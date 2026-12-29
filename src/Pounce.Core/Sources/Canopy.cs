using System.Net;
using System.Net.Http.Json;

namespace Pounce.Core.Sources;

/// <summary>
/// Amazon prices from Canopy. A shop's ID is its Amazon country, such as "UK", and a listing's is its ASIN.
/// It never tries a request again, because every one counts towards the monthly limit.
/// </summary>
public sealed class Canopy(HttpClient http, string apiKey) : IPriceReader, IProductSearch
{
    public string Key => "canopy";
    public string Name => "Canopy";

    /// <summary>Canopy is on pay as you go and may never stop by itself, so this caps its bill at $9 a month.</summary>
    public int? MonthlyRequests => 1000;
    public int FreeRequests => 100;

    /// <summary>The day the Owner turned on pay as you go. Its free requests start again then too.</summary>
    public int BillingDay => 24;

    /// <summary>One request is $0.01, so this is slightly high on purpose.</summary>
    public decimal CostPerRequest => 0.01m;

    public async Task<PriceResult> GetPriceAsync(ListingRef listing, CancellationToken cancellationToken)
    {
        using var response = await AskAsync("product/offers", listing.Shop, $"asin={Uri.EscapeDataString(listing.ExternalId)}", cancellationToken);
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

    public async Task<IReadOnlyList<ListingCandidate>> SearchAsync(ProductQuery query, ShopRef shop, CancellationToken cancellationToken)
    {
        using var response = await AskAsync("search", shop, $"limit=20&searchTerm={Uri.EscapeDataString(query.Name)}", cancellationToken);
        response.EnsureSuccessStatusCode();
        var answer = await response.Content.ReadFromJsonAsync<Answer>(cancellationToken);
        // Saying "nothing found" when the search broke would send someone looking for a different product.
        var results = answer?.Data?.AmazonProductSearchResults?.ProductResults?.Results
            ?? throw new InvalidDataException("Canopy left out the results");
        // An advert can repeat a product that's also in the ordinary results.
        return [.. results.Where(result => result is { Asin.Length: > 0, Title.Length: > 0 }).DistinctBy(result => result.Asin)
            .Select(result => (Listing: new ListingRef(shop, result.Asin!), result.Title, result.Price))
            .Select(result => new ListingCandidate(
                result.Listing, result.Title!, result.Price is { Currency: "GBP", Value: > 0 } price ? price.Value : null, AddressOf(result.Listing)))];
    }

    public Uri? AddressOf(ListingRef listing) =>
        listing.Shop.ExternalId == "UK" ? new Uri($"https://www.amazon.co.uk/dp/{Uri.EscapeDataString(listing.ExternalId)}") : null;

    private async Task<HttpResponseMessage> AskAsync(string path, ShopRef shop, string query, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"https://rest.canopyapi.co/api/amazon/{path}?domain={Uri.EscapeDataString(shop.ExternalId)}&{query}");
        request.Headers.Add("API-KEY", apiKey);
        return await http.SendAsync(request, cancellationToken);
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
    private sealed record Data(Product? AmazonProduct, SearchResults? AmazonProductSearchResults);
    private sealed record SearchResults(ResultPage? ProductResults);
    private sealed record ResultPage(List<Result>? Results);
    private sealed record Result(string? Asin, string? Title, Money? Price);
    private sealed record Product(OfferPage? OffersPaginated);
    private sealed record OfferPage(List<Offer>? Offers);
    private sealed record Offer(Money? Price, bool? ConditionIsNew, int? MinimumOrderQuantity, Delivery? Delivery, Seller? Seller);
    private sealed record Delivery(Money? Price);
    private sealed record Seller(string? Name);
    private sealed record Money(decimal Value, string Currency, string? Display);
}
