using System.Net;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Pounce.Web.Pages;
using Pounce.Web.Products;

namespace Pounce.Web.Tests;

public class WatchListTests : WebTest
{
    private static WatchSummary Kettle(decimal? price = 25, decimal? change = 0, WatchStatus status = WatchStatus.Waiting, bool delivery = true) =>
        new(Guid.NewGuid(), "Kettle", "Amazon", 20, price is { } amount ? new BestPrice(amount, delivery) : null, change, status);

    private IRenderedComponent<Home> Open(params WatchSummary[] watches)
    {
        Watches.List = () => Task.FromResult<IReadOnlyList<WatchSummary>?>(watches);
        return Render<Home>();
    }

    /// <summary>What the only product's row says, by column.</summary>
    private static string Cell(IRenderedComponent<Home> page, string column) =>
        page.Find($"tbody td[data-label='{column}']").TextContent.Trim();

    [Fact]
    public void Empty_list_says_what_will_appear_and_how_to_start()
    {
        var page = Open();

        Assert.Equal("Watch list - Pounce", TitleOf(page));
        Assert.Equal("Watch list", Assert.Single(page.FindAll("h1")).TextContent);
        Assert.Contains("Products you watch will appear here", page.Markup);
        Assert.Equal("Add products", Assert.Single(page.FindAll("a[href=add]")).TextContent.Trim());
    }

    [Fact]
    public void Product_shows_its_shop_price_and_target()
    {
        var page = Open(Kettle(price: 1280));

        Assert.Contains("Kettle", Cell(page, "Product"));
        Assert.Contains("Amazon", Cell(page, "Product"));
        Assert.Equal("£1,280.00", Cell(page, "Best price"));
        Assert.Equal("£20.00", Cell(page, "Target price"));
        Assert.Single(page.FindAll("a[href=add]"));
        Assert.DoesNotContain("No products yet", page.Markup);
    }

    [Fact]
    public void Unknown_delivery_and_missing_prices_are_said_in_words()
    {
        Assert.Contains("Delivery not included", Cell(Open(Kettle(delivery: false)), "Best price"));

        var unpriced = Open(Kettle(price: null, change: null));
        Assert.Equal("No price yet", Cell(unpriced, "Best price"));
        Assert.Equal("Unknown", Cell(unpriced, "Since last check"));
    }

    [Theory]
    [InlineData(-21.4, "↓ −£21.40")]
    [InlineData(30, "↑ +£30.00")]
    [InlineData(0, "No change")]
    public void Change_has_an_arrow_and_a_sign(double change, string expected) =>
        Assert.Equal(expected, Cell(Open(Kettle(change: (decimal)change)), "Since last check"));

    [Theory]
    [InlineData(WatchStatus.Waiting, "Waiting")]
    [InlineData(WatchStatus.BelowTarget, "Below target")]
    [InlineData(WatchStatus.ChecksDelayed, "Checks delayed")]
    [InlineData(WatchStatus.NoLongerFound, "No longer found")]
    public void Status_has_words_and_an_icon(WatchStatus status, string expected)
    {
        var page = Open(Kettle(status: status));

        Assert.Equal(expected, Cell(page, "Status"));
        Assert.Single(page.FindAll("td[data-label=Status] svg"));
    }

    [Fact]
    public void Loading_is_announced_and_never_looks_like_an_empty_list()
    {
        var answer = new TaskCompletionSource<IReadOnlyList<WatchSummary>?>();
        Watches.List = () => answer.Task;

        var page = Render<Home>();

        Assert.Equal("Loading your watch list", page.Find("[role=status]").TextContent);
        Assert.DoesNotContain("No products yet", page.Markup);
        answer.SetResult([Kettle()]);
        page.WaitForAssertion(() => Assert.Contains("Kettle", Cell(page, "Product")));
    }

    [Fact]
    public void Failure_is_explained_and_can_be_tried_again()
    {
        Watches.List = () => Task.FromResult<IReadOnlyList<WatchSummary>?>(null);
        var page = Render<Home>();
        Assert.Contains("couldn’t load your watch list", page.Find("[role=alert]").TextContent);
        Assert.DoesNotContain("No products yet", page.Markup);

        Watches.List = () => Task.FromResult<IReadOnlyList<WatchSummary>?>([Kettle()]);
        page.FindAll("button").Single(button => button.TextContent.Trim() == "Try again").Click();

        Assert.Contains("Kettle", Cell(page, "Product"));
        Assert.Equal("", page.Find("[role=alert]").TextContent.Trim());
    }

    private sealed class FakeApi(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal((HttpMethod.Get, "https://pounce.example/api/product-watches"), (request.Method, request.RequestUri!.ToString()));
            return Task.FromResult(answer());
        }
    }

    private static Task<IReadOnlyList<WatchSummary>?> Ask(Func<HttpResponseMessage> answer) =>
        new ProductWatches(new HttpClient(new FakeApi(answer)) { BaseAddress = new Uri("https://pounce.example/") }).ListAsync();

    private static Func<HttpResponseMessage> Answering(HttpStatusCode status, string body) =>
        () => new HttpResponseMessage(status) { Content = new StringContent(body) };

    [Fact]
    public async Task List_is_read_from_the_api()
    {
        var id = Guid.NewGuid();

        var watches = await Ask(Answering(HttpStatusCode.OK, $$"""
            [{"id":"{{id}}","name":"Kettle","shop":"Amazon","targetPrice":20,"bestPrice":{"amount":19.5,"currency":"GBP","includesDelivery":true},"change":-1,"status":"BelowTarget"}]
            """));

        Assert.Equal(new WatchSummary(id, "Kettle", "Amazon", 20, new BestPrice(19.5m, true), -1, WatchStatus.BelowTarget), Assert.Single(watches!));
    }

    [Fact]
    public async Task Failed_or_unreadable_answer_is_not_an_empty_list()
    {
        Assert.Null(await Ask(Answering(HttpStatusCode.InternalServerError, "[]")));
        Assert.Null(await Ask(Answering(HttpStatusCode.OK, "<html>")));
        Assert.Null(await Ask(() => throw new HttpRequestException("offline")));
    }

    [Fact]
    public async Task Expired_login_goes_back_to_sign_in()
    {
        var expired = new AccessTokenResult(AccessTokenResultStatus.RequiresRedirect, new AccessToken(), "authentication/login",
            new InteractiveRequestOptions { Interaction = InteractionType.GetToken, ReturnUrl = "http://localhost/" });

        Assert.Null(await Ask(() => throw new AccessTokenNotAvailableException(Navigation, expired, [])));

        AssertSentTo("authentication/login", InteractionType.GetToken);
    }
}
