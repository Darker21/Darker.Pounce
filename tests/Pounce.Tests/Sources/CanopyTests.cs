using System.Net;
using System.Text;
using Pounce.Core.Sources;

namespace Pounce.Tests.Sources;

public class CanopyTests
{
    private const string Amazon = """{"price":{"value":302.26,"currency":"GBP"},"conditionIsNew":true,"minimumOrderQuantity":1,"delivery":{"price":{"value":0,"currency":"GBP","display":"FREE delivery Monday, 21 December"}},"seller":{"name":"Amazon"}}""";

    [Fact]
    public async Task Cheapest_new_offer_counts_its_delivery()
    {
        var result = await AskAsync(Offers(
            Offer(299, 15, "£15.00 delivery 23 December", "Dear delivery"),
            Amazon,
            Offer(100, 0, "FREE delivery", "Used", isNew: false),
            Offer(200, 0, "FREE delivery", "Only in tens", minimum: 10)));

        Assert.Equal(new PriceResult.Found(302.26m, "GBP", Condition.New, Delivery: 0, InStock: null, Seller: "Amazon"), result);
    }

    [Theory]
    [InlineData(0, "FREE delivery Monday, 21 December Or fastest delivery Sunday, 20 December", 0.0)]
    [InlineData(0, "FREE delivery Thursday, 24 December on your first order to UK or Ireland", null)]
    [InlineData(0, "FREE delivery on orders over £35", null)]
    [InlineData(0, "FREE delivery for Prime members", null)]
    [InlineData(0, null, null)]
    [InlineData(4.99, "£4.99 delivery 23 - 24 December", 4.99)]
    public async Task Delivery_is_only_free_when_there_are_no_conditions(double cost, string? text, double? expected)
    {
        var found = Assert.IsType<PriceResult.Found>(await AskAsync(Offers(Offer(8.91m, (decimal)cost, text, "Amazon"))));

        Assert.Equal((decimal?)expected, found.Delivery);
    }

    [Fact]
    public async Task Offer_with_almost_nothing_filled_in_still_has_a_price()
    {
        var result = await AskAsync(Offers("""{"price":{"value":5,"currency":"GBP"},"conditionIsNew":true,"delivery":null,"seller":null}"""));

        Assert.Equal(new PriceResult.Found(5, "GBP", Condition.New), result);
    }

    [Fact]
    public async Task Product_nobody_sells_new_is_not_treated_as_gone() =>
        Assert.IsType<PriceResult.Failed>(await AskAsync(Offers(Offer(100, 0, "FREE delivery", "Used", isNew: false))));

    [Theory]
    [InlineData("""{"data":{"amazonProduct":{"offersPaginated":null}}}""", typeof(PriceResult.NotFound))]
    [InlineData("""{"data":{"amazonProduct":null}}""", typeof(PriceResult.NotFound))]
    [InlineData("""{"data":{"amazonProduct":null},"errors":[{"code":"PRODUCT_NOT_FOUND"}]}""", typeof(PriceResult.NotFound))]
    [InlineData("""{"data":{"amazonProduct":null},"errors":[{"code":"TIMEOUT"}]}""", typeof(PriceResult.Failed))]
    public async Task Missing_product_is_told_apart_from_a_problem(string answer, Type expected) =>
        Assert.IsType(expected, await AskAsync(answer));

    [Theory]
    [InlineData(429, typeof(PriceResult.RateLimited))]
    [InlineData(402, typeof(PriceResult.RateLimited))]
    [InlineData(401, typeof(PriceResult.Failed))]
    [InlineData(500, typeof(PriceResult.Failed))]
    public async Task Refusals_and_errors_are_asked_only_once(int status, Type expected)
    {
        var canopy = new FakeCanopy("{}", (HttpStatusCode)status);

        Assert.IsType(expected, await AskAsync(canopy));

        Assert.Single(canopy.Requests);
    }

    [Fact]
    public async Task Search_lists_each_product_once_with_a_plain_link()
    {
        var canopy = new FakeCanopy("""
            {"data":{"amazonProductSearchResults":{"productResults":{"results":[
              {"asin":"B0DKFMSMYK","title":"Ryzen 7 9800X3D","price":{"value":302.26,"currency":"GBP"},"sponsored":true,"url":"https://www.amazon.co.uk/x/dp/B0DKFMSMYK/ref=abc"},
              {"asin":"B0DKFMSMYK","title":"Ryzen 7 9800X3D","price":{"value":302.26,"currency":"GBP"}},
              {"asin":"B0DQ86KCP2","title":"Ryzen 7 9800X3D Tray","price":null},
              {"asin":null,"title":"Broken"}]}}}}
            """);

        var found = await SearchAsync(canopy);

        var uk = new ShopRef("UK");
        Assert.Equal(
            [new(new(uk, "B0DKFMSMYK"), "Ryzen 7 9800X3D", 302.26m, new Uri("https://www.amazon.co.uk/dp/B0DKFMSMYK")),
             new(new(uk, "B0DQ86KCP2"), "Ryzen 7 9800X3D Tray", null, new Uri("https://www.amazon.co.uk/dp/B0DQ86KCP2"))], found);
        var request = Assert.Single(canopy.Requests);
        Assert.Equal("https://rest.canopyapi.co/api/amazon/search?domain=UK&limit=20&searchTerm=9800X3D%20%26%20box", request.RequestUri!.AbsoluteUri);
        Assert.Equal(["made-up-key"], request.Headers.GetValues("API-KEY"));
    }

    [Theory]
    [InlineData("UK", "https://www.amazon.co.uk/dp/B0DKFMSMYK")]
    [InlineData("DE", null)]
    public void Address_is_only_known_for_the_uk(string shop, string? expected) =>
        Assert.Equal(expected, new Canopy(new HttpClient(), "made-up-key").AddressOf(new(new(shop), "B0DKFMSMYK"))?.ToString());

    [Fact]
    public void Monthly_limit_caps_what_canopy_can_cost()
    {
        var canopy = new Canopy(new HttpClient(), "made-up-key");

        Assert.Equal("canopy", canopy.Key);
        Assert.Equal((1000, 100, 0.01m), (canopy.MonthlyRequests, canopy.FreeRequests, canopy.CostPerRequest));
        Assert.Equal(9m, (canopy.MonthlyRequests - canopy.FreeRequests) * canopy.CostPerRequest);
    }

    [Fact]
    public async Task Time_to_wait_is_passed_on()
    {
        var canopy = new FakeCanopy("{}", HttpStatusCode.TooManyRequests) { RetryAfter = TimeSpan.FromSeconds(90) };

        Assert.Equal(new PriceResult.RateLimited(TimeSpan.FromSeconds(90)), await AskAsync(canopy));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""[{"price":{"value":5,"currency":"USD"},"conditionIsNew":true}]""")]
    [InlineData("""[{"price":{"value":0,"currency":"GBP"},"conditionIsNew":true}]""")]
    [InlineData("""[{"price":null,"conditionIsNew":true}]""")]
    public async Task Offers_without_a_price_in_pounds_are_never_used(string offers) =>
        Assert.IsType<PriceResult.Failed>(await AskAsync("""{"data":{"amazonProduct":{"offersPaginated":{"offers":""" + offers + "}}}}"));

    [Fact]
    public async Task Search_only_shows_prices_in_pounds()
    {
        var found = await SearchAsync(new FakeCanopy("""
            {"data":{"amazonProductSearchResults":{"productResults":{"results":[
              {"asin":"1","title":"Dollars","price":{"value":5,"currency":"USD"}},
              {"asin":"2","title":"Nothing","price":{"value":0,"currency":"GBP"}},
              {"asin":"3","title":""}]}}}}
            """));

        Assert.Equal([("Dollars", null), ("Nothing", null)], found.Select(match => (match.Title, match.Price)));
    }

    [Fact]
    public async Task Broken_search_is_not_mistaken_for_finding_nothing()
    {
        await Assert.ThrowsAsync<HttpRequestException>(() => SearchAsync(new FakeCanopy("{}", HttpStatusCode.InternalServerError)));
        await Assert.ThrowsAsync<InvalidDataException>(() => SearchAsync(new FakeCanopy("""{"data":{"amazonProductSearchResults":null}}""")));
    }

    private static Task<IReadOnlyList<ListingCandidate>> SearchAsync(FakeCanopy canopy) => new Canopy(new HttpClient(canopy), "made-up-key")
        .SearchAsync(new ProductQuery("9800X3D & box"), new ShopRef("UK"), TestContext.Current.CancellationToken);

    [Fact]
    public async Task Key_goes_in_a_header_and_never_in_the_address()
    {
        var canopy = new FakeCanopy(Offers(Amazon));

        await AskAsync(canopy);

        var request = Assert.Single(canopy.Requests);
        Assert.Equal("https://rest.canopyapi.co/api/amazon/product/offers?domain=UK&asin=B0%26x", request.RequestUri!.AbsoluteUri);
        Assert.Equal(["made-up-key"], request.Headers.GetValues("API-KEY"));
    }

    private static Task<PriceResult> AskAsync(string answer) => AskAsync(new FakeCanopy(answer));

    private static Task<PriceResult> AskAsync(FakeCanopy canopy) => new Canopy(new HttpClient(canopy), "made-up-key")
        .GetPriceAsync(new ListingRef(new ShopRef("UK"), "B0&x"), TestContext.Current.CancellationToken);

    private static string Offers(params string[] offers) =>
        """{"data":{"amazonProduct":{"offersPaginated":{"offers":[""" + string.Join(",", offers) + "]}}}}";

    private static string Offer(decimal price, decimal delivery, string? text, string seller, bool isNew = true, int minimum = 1) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            price = new { value = price, currency = "GBP" },
            conditionIsNew = isNew,
            minimumOrderQuantity = minimum,
            delivery = new { price = new { value = delivery, currency = "GBP", display = text } },
            seller = new { name = seller },
        });

    private sealed class FakeCanopy(string answer, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public TimeSpan? RetryAfter { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var response = new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
            if (RetryAfter is { } wait) response.Headers.RetryAfter = new(wait);
            return Task.FromResult(response);
        }
    }
}
