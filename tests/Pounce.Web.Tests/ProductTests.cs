using Microsoft.AspNetCore.Components;
using MudBlazor;
using Pounce.Web.Pages;
using Pounce.Web.Products;

namespace Pounce.Web.Tests;

public class ProductTests : WebTest
{
    private static readonly Guid Id = Guid.NewGuid();
    private static readonly DateTimeOffset Checked = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    private static DayPrice Day(int day, decimal amount, bool delivery = true) => new(new DateOnly(2026, 12, day), amount, delivery);

    private static ShopPrice At(string shop, decimal? amount = null, string reference = "1", bool delivery = true, bool gone = false) =>
        new(shop, reference, amount is { } known ? new BestPrice(known, delivery) : null, amount is null ? null : Checked, gone);

    private static WatchDetails Kettle(decimal? best, DayPrice[] history, params ShopPrice[] shops) => Kettle(best, WatchStatus.Waiting, history, shops);

    private static WatchDetails Kettle(decimal? best, WatchStatus status, DayPrice[] history, params ShopPrice[] shops) => new(
        new WatchSummary(Id, "Kettle", "Amazon", 20, best is { } amount ? new BestPrice(amount, true) : null, null, status), history, shops, new DateTimeOffset(2027, 3, 19, 12, 0, 0, TimeSpan.Zero));

    private IRenderedComponent<Product> Open(WatchDetails? watch, bool answered = true)
    {
        Watches.Show = id => Task.FromResult((id == Id ? watch : null, answered));
        return Render<Product>(page => page.Add(p => p.Id, Id));
    }

    [Fact]
    public void Shows_the_name_best_price_and_status()
    {
        var page = Open(Kettle(25, [Day(19, 25)], At("Amazon", 25)));

        Assert.Equal("Kettle", Assert.Single(page.FindAll("h1")).TextContent);
        Assert.Contains("£25.00", page.Markup);
        Assert.Contains("Waiting", page.Markup);
        Assert.Equal("", page.FindAll("a").Single(link => link.TextContent == "Back to watch list").GetAttribute("href"));
    }

    [Theory]
    [InlineData(25, "At Amazon. Your target is £20.00. This is £5.00 above it.")]
    [InlineData(20, "At Amazon. Your target is £20.00. That’s exactly this price.")]
    [InlineData(18.5, "At Amazon. Your target is £20.00. This is £1.50 below it.")]
    public void Price_is_compared_with_the_target(double price, string expected) =>
        Assert.Contains(expected, Open(Kettle((decimal)price, [], At("Amazon", (decimal)price))).Markup);

    [Fact]
    public void Product_without_a_price_says_when_to_expect_one()
    {
        var page = Open(Kettle(null, [], At("Amazon")));

        Assert.Contains("The first price can take up to a day", page.Markup);
        Assert.Contains("The chart appears once there are prices from two different days", page.Markup);
        Assert.Empty(page.FindAll("details"));
    }

    [Fact]
    public void Chart_is_also_given_in_words_and_figures()
    {
        var page = Open(Kettle(18, [Day(17, 25), Day(18, 26.5m, delivery: false), Day(19, 18)], At("Amazon", 18)));

        Assert.Contains("From 17 December 2026 to 19 December 2026, the best price was between £18.00 and £26.50.", page.Markup);
        Assert.Equal(
            ["19 December 2026 £18.00", "18 December 2026 £26.50, delivery not included", "17 December 2026 £25.00"],
            page.FindAll("details tbody tr").Select(row => string.Join(" ", row.Children.Select(cell => cell.TextContent.Trim()))));
        // Screen readers get the words and figures instead.
        Assert.Equal("true", page.Find("svg.mud-chart-line").ParentElement!.Closest("[aria-hidden]")!.GetAttribute("aria-hidden"));
        Assert.Contains("Your target", page.Markup);
    }

    [Fact]
    public void Steady_price_is_described_as_one() =>
        Assert.Contains("The best price stayed at £25.00", Open(Kettle(25, [Day(18, 25), Day(19, 25)], At("Amazon", 25))).Markup);

    [Fact]
    public void Every_shop_is_listed_and_repeated_ones_can_be_told_apart()
    {
        var page = Open(Kettle(25, [Day(19, 25)], At("Amazon", 25, "B01", delivery: false), At("Scan", 30, "S1"), At("Amazon", null, "B02", gone: true)));

        var shops = page.FindAll("li").Select(shop => shop.TextContent).ToList();
        Assert.Contains("B01", shops[0]);
        Assert.Contains("Delivery not included", shops[0]);
        Assert.Contains("19 December 2026", shops[0]);
        Assert.DoesNotContain("S1", shops[1]);
        Assert.Contains("B02", shops[2]);
        Assert.Contains("No price yet", shops[2]);
        Assert.Contains("No longer found", shops[2]);
    }

    [Fact]
    public void Each_shop_with_an_address_links_to_it_in_a_new_tab()
    {
        static ShopPrice Linked(string shop, string reference) => At(shop, 25, reference) with { Address = new Uri($"https://shop.example/{reference}") };
        var page = Open(Kettle(25, [], Linked("Amazon", "B01"), Linked("Amazon", "B02"), Linked("Scan", "S1"), At("Manual", 25)));

        var links = page.FindAll("li a");

        Assert.Equal(["https://shop.example/B01", "https://shop.example/B02", "https://shop.example/S1"], links.Select(link => link.GetAttribute("href")));
        Assert.Equal(
            ["View at Amazon, B01, opens in a new tab", "View at Amazon, B02, opens in a new tab", "View at Scan, opens in a new tab"],
            links.Select(link => link.GetAttribute("aria-label")));
        Assert.All(links, link => Assert.Equal(("_blank", "noopener noreferrer"), (link.GetAttribute("target"), link.GetAttribute("rel"))));
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<IComponent> page, string text) => page.FindAll("button").Single(b => b.TextContent.Trim() == text);

    private IRenderedComponent<IComponent> OpenWithToasts(WatchDetails watch)
    {
        Watches.Show = _ => Task.FromResult<(WatchDetails?, bool)>((watch, true));
        Navigation.NavigateTo($"products/{Id}");
        return Render(builder =>
        {
            builder.OpenComponent<MudSnackbarProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<Product>(1);
            builder.AddAttribute(2, nameof(Product.Id), Id);
            builder.CloseComponent();
        });
    }

    [Fact]
    public void Expired_product_can_be_renewed()
    {
        var page = OpenWithToasts(Kettle(null, WatchStatus.Expired, [], At("Amazon")));
        Assert.Contains("Expired", page.Markup);
        Assert.Contains("Pounce stopped checking this on 19 March 2027. Renew it to check prices again.", page.Markup);
        Assert.DoesNotContain("up to a day", page.Markup);

        Watches.Show = _ => Task.FromResult<(WatchDetails?, bool)>((Kettle(25, [], At("Amazon", 25)), true));
        Button(page, "Renew").Click();

        Assert.Equal([$"renew {Id}"], Watches.Changes);
        Assert.Contains("Pounce will check this until 19 March 2027.", page.Markup);
        page.WaitForAssertion(() => Assert.Contains("Kettle renewed until 19 March 2027", page.Markup));
    }

    [Fact]
    public void Failed_changes_say_so_and_keep_the_product()
    {
        (Watches.CanRenew, Watches.CanStop) = (null, false);
        var page = Open(Kettle(25, [], At("Amazon", 25)));

        Button(page, "Renew").Click();
        Assert.Contains("couldn’t renew this", page.Find("[role=alert]").TextContent);
        Button(page, "I bought it").Click();
        Assert.Contains("couldn’t stop watching this", page.Find("[role=alert]").TextContent);

        Assert.Equal("Kettle", page.Find("h1").TextContent);
    }

    [Fact]
    public void Buying_it_stops_the_watch_and_can_be_undone()
    {
        var page = OpenWithToasts(Kettle(25, [], At("Amazon", 25)));

        Button(page, "I bought it").Click();
        Assert.Contains("because you bought it", page.Markup);
        JSInterop.VerifyFocusAsyncInvoke();
        page.WaitForAssertion(() => Button(page, "Undo"));
        Button(page, "Undo").Click();

        Assert.Equal([$"stop {Id}", $"undo {Id}"], Watches.Changes);
        page.WaitForAssertion(() => Assert.Equal("Kettle", page.Find("h1").TextContent));
    }

    [Fact]
    public void Undoing_from_another_page_goes_back_to_the_product()
    {
        var page = OpenWithToasts(Kettle(25, [], At("Amazon", 25)));
        Button(page, "I bought it").Click();
        page.WaitForAssertion(() => Button(page, "Undo"));
        Navigation.NavigateTo("");

        Button(page, "Undo").Click();

        page.WaitForAssertion(() => Assert.EndsWith($"products/{Id}", Navigation.Uri));
    }

    [Fact]
    public void Undoing_too_late_says_how_to_watch_it_again()
    {
        Watches.CanUndo = false;
        var page = OpenWithToasts(Kettle(25, [], At("Amazon", 25)));
        Button(page, "I bought it").Click();
        page.WaitForAssertion(() => Button(page, "Undo"));

        Button(page, "Undo").Click();

        page.WaitForAssertion(() => Assert.Contains("Add Kettle again", page.Markup));
    }

    [Fact]
    public void Product_they_do_not_watch_is_explained()
    {
        var page = Open(null);

        Assert.Contains("You aren’t watching this product", page.Markup);
        Assert.Equal("", page.Find("[role=alert]").TextContent.Trim());
    }

    [Fact]
    public void Failure_can_be_tried_again()
    {
        var page = Open(null, answered: false);
        Assert.Contains("couldn’t load this product", page.Find("[role=alert]").TextContent);

        Watches.Show = _ => Task.FromResult<(WatchDetails?, bool)>((Kettle(25, [], At("Amazon", 25)), true));
        page.FindAll("button").Single(button => button.TextContent.Trim() == "Try again").Click();

        Assert.Equal("Kettle", page.Find("h1").TextContent);
        Assert.Equal("", page.Find("[role=alert]").TextContent.Trim());
    }

    [Fact]
    public void Loading_is_announced()
    {
        Watches.Show = _ => new TaskCompletionSource<(WatchDetails?, bool)>().Task;

        var page = Render<Product>(product => product.Add(p => p.Id, Id));

        Assert.Equal("Loading the product", page.Find("[role=status]").TextContent);
    }
}
