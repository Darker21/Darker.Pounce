using Bunit.TestDoubles;
using MudBlazor;
using Pounce.Web.Alerts;
using Pounce.Web.Layout;
using Pounce.Web.Login;

namespace Pounce.Web.Tests;

public class AlertTrayTests : WebTest
{
    private static readonly DateTimeOffset Today = new(2026, 12, 19, 14, 7, 0, TimeSpan.Zero);
    private static readonly AlertSummary Kettle = new(Guid.NewGuid(), AlertType.TargetPrice, Guid.NewGuid(), "Kettle", "Amazon", 19.5m, IncludesDelivery: false, 0, Today, Read: false);
    private static readonly AlertSummary Lamp = new(Guid.NewGuid(), AlertType.TargetPrice, Guid.NewGuid(), "Lamp", "Amazon", 8, IncludesDelivery: true, 0, Today.AddDays(-1), Read: false);
    private static readonly AlertSummary Old = new(Guid.NewGuid(), AlertType.TargetPrice, Guid.NewGuid(), "Toaster", "Amazon", 30, IncludesDelivery: true, 0, Today.AddDays(-2), Read: true);

    private readonly BunitAuthorizationContext _signIn;

    public AlertTrayTests()
    {
        _signIn = this.AddAuthorization();
        _signIn.SetAuthorized("owner@pounce.example");
        Alerts.Answer = new(2, [Kettle, Lamp, Old]);
    }

    private IRenderedComponent<MainLayout> Show() => Render<MainLayout>(layout => layout.Add(l => l.Body, "<p>page</p>"));

    private static string BellName(IRenderedComponent<MainLayout> layout) => layout.Find("button[aria-label^='Alerts']").GetAttribute("aria-label")!;

    private static IRenderedComponent<MudPopoverProvider> Open(IRenderedComponent<MainLayout> layout)
    {
        // Finds and clicks in one step, so the page can't be redrawn in between.
        layout.InvokeAsync(() => layout.Find("button[aria-label^='Alerts']").Click());
        return layout.FindComponent<MudPopoverProvider>();
    }

    [Fact]
    public void Bell_says_how_many_are_unread_and_the_tray_lists_them()
    {
        var layout = Show();
        Assert.Equal("Alerts, 2 unread", BellName(layout));

        var tray = Open(layout);

        tray.WaitForAssertion(() =>
        {
            var items = tray.FindAll("[role=menuitem]").Select(item => item.TextContent).ToList();
            Assert.Equal(4, items.Count);
            Assert.Contains("Mark all as read", items[0]);
            Assert.Contains("Kettle", items[1]);
            Assert.Contains("Reached your target: £19.50 at Amazon, delivery not included", items[1]);
            Assert.Contains("Unread, 19 December 2026", items[1]);
            Assert.DoesNotContain("delivery", items[2]);
            Assert.DoesNotContain("Unread", items[3]);
        });
    }

    [Fact]
    public void Opening_an_alert_goes_to_its_product_and_marks_it_as_read()
    {
        var layout = Show();
        var tray = Open(layout);
        var item = tray.WaitForElement($"a[href='products/{Kettle.WatchId}']");

        item.Click();
        // The browser follows the link itself.
        Navigation.NavigateTo($"products/{Kettle.WatchId}");

        layout.WaitForAssertion(() => Assert.Equal("Alerts, 1 unread", BellName(layout)));
        Assert.Equal(["list", $"read {Kettle.Id}", "list"], Alerts.Calls);
    }

    [Fact]
    public void Marking_all_as_read_clears_the_count_up_to_the_newest_one_shown()
    {
        var layout = Show();
        var tray = Open(layout);

        tray.WaitForElements("[role=menuitem]")[0].Click();

        layout.WaitForAssertion(() => Assert.Equal("Alerts, none unread", BellName(layout)));
        Assert.Equal("read up to 19 December", Alerts.Calls[1]);
        Assert.DoesNotContain("Mark all as read", Open(layout).Markup);
    }

    [Fact]
    public void Failing_to_mark_them_says_so_and_keeps_the_count()
    {
        Alerts.CanRead = false;
        var layout = Show();

        Open(layout).WaitForElements("[role=menuitem]")[0].Click();

        layout.WaitForAssertion(() => Assert.Contains("couldn’t mark your alerts as read", layout.FindComponent<MudSnackbarProvider>().Markup));
        Assert.Equal("Alerts, 2 unread", BellName(layout));
    }

    [Theory]
    [InlineData(0, "No longer found at Amazon. No other shops are being checked daily.")]
    [InlineData(1, "No longer found at Amazon. 1 other shop is still checked daily.")]
    [InlineData(2, "No longer found at Amazon. 2 other shops are still checked daily.")]
    public void Gone_listing_says_whether_other_shops_are_still_checked(int others, string expected)
    {
        var gone = new AlertSummary(Guid.NewGuid(), AlertType.ListingGone, Guid.NewGuid(), "Kettle", "Amazon", null, false, others, Today, Read: false);
        Alerts.Answer = new(1, [gone]);

        var tray = Open(Show());

        var item = tray.WaitForElement($"a[href='products/{gone.WatchId}']");
        Assert.Contains(expected, item.TextContent);
    }

    [Fact]
    public void Broken_source_is_named_by_its_shop_and_opens_nothing()
    {
        var broken = new AlertSummary(Guid.NewGuid(), AlertType.SourceBroken, null, null, "Amazon", null, false, 0, Today, Read: false);
        Alerts.Answer = new(1, [broken]);
        var layout = Show();
        var tray = Open(layout);

        tray.WaitForAssertion(() => Assert.Contains("Amazon checks may be broken", tray.Markup));
        Assert.Contains("Most Amazon listings checked recently weren’t found.", tray.Markup);
        Assert.Empty(tray.FindAll("a[href^='products']"));

        tray.WaitForElements("[role=menuitem]").Last().Click();

        layout.WaitForAssertion(() => Assert.Equal("Alerts, none unread", BellName(layout)));
        Assert.Contains($"read {broken.Id}", Alerts.Calls);
    }

    [Fact]
    public void Nothing_to_show_says_what_will_appear()
    {
        Alerts.Answer = new(0, []);

        var tray = Open(Show());

        tray.WaitForAssertion(() => Assert.Contains("When a price reaches your target", tray.Markup));
    }

    [Fact]
    public void Failing_to_load_says_so_and_the_next_page_tries_again()
    {
        Alerts.Answer = null;
        var layout = Show();
        var tray = Open(layout);
        tray.WaitForAssertion(() => Assert.Contains("couldn’t load your alerts", tray.Markup));

        Alerts.Answer = new(1, [Kettle]);
        Navigation.NavigateTo("add");

        layout.WaitForAssertion(() => Assert.Equal("Alerts, 1 unread", BellName(layout)));
    }

    [Fact]
    public void Signing_out_does_not_ask_for_alerts()
    {
        Show();

        Navigation.NavigateTo("authentication/logout");

        Assert.Equal(["list"], Alerts.Calls);
    }

    [Fact]
    public void Person_without_a_role_has_no_bell()
    {
        Accounts.Answer = new(AccountState.NoRole);

        Assert.Empty(Show().FindAll("button[aria-label^='Alerts']"));
        Assert.Empty(Alerts.Calls);
    }
}
