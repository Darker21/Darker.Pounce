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

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") });
        }
    }
}
