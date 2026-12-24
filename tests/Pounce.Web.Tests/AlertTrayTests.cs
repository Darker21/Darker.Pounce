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

    [Theory]
    [InlineData(AlertType.BudgetNearlyUsedUp, "The budget is nearly used up", "At least 80% of the month’s budget is spent.")]
    [InlineData(AlertType.BudgetUsedUp, "The budget is used up", "have stopped until next month, or until an Owner raises the budget.")]
    [InlineData(AlertType.RequestsNearlyUsedUp, "Daily Amazon checks have stopped", "80% of the month’s requests are used, and the rest are kept for searches.")]
    [InlineData(AlertType.RequestsUsedUp, "Amazon searches have stopped too", "All of the month’s requests are used.")]
    public void Budget_alert_says_what_happens_and_opens_the_budget_page(AlertType type, string title, string text)
    {
        var alert = new AlertSummary(Guid.NewGuid(), type, null, null, "Amazon", null, false, 0, Today, Read: false);
        Alerts.Answer = new(1, [alert]);
        var layout = Show();
        var tray = Open(layout);

        var item = tray.WaitForElement("a[href=budget]");
        Assert.Contains(title, item.TextContent);
        Assert.Contains(text, item.TextContent);
        item.Click();

        layout.WaitForAssertion(() => Assert.Contains($"read {alert.Id}", Alerts.Calls));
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

    private static AlertSummary Failing(Forwarding forwarding) =>
        new(Guid.NewGuid(), AlertType.ChecksFailing, null, null, "Amazon", null, false, 0, Today, Read: false, forwarding);

    [Fact]
    public void Owner_can_tell_the_people_whose_products_are_failing()
    {
        var failing = Failing(Forwarding.Ready);
        Alerts.Answer = new(1, [failing]);
        var layout = Show();
        var tray = Open(layout);
        tray.WaitForAssertion(() => Assert.Contains("Some Amazon checks keep failing", tray.Markup));
        Assert.Contains("the problem is probably with those products", tray.Markup);

        tray.FindAll("[role=menuitem]").Single(item => item.TextContent.Contains("Tell people watching failing Amazon products")).Click();
        Answer(layout, "Tell people");

        layout.WaitForAssertion(() => Assert.Contains("People will see this under their bell now", layout.FindComponent<MudSnackbarProvider>().Markup));
        Assert.Contains($"forward {failing.Id}", Alerts.Calls);
        layout.WaitForAssertion(() => Assert.Equal("Alerts, none unread", BellName(layout)));
        Assert.Contains("The people watching them have been told.", Open(layout).Markup);
    }

    [Theory]
    [InlineData(false, "This has changed since you opened it")]
    [InlineData(null, "couldn’t tell them")]
    public void Failing_to_tell_them_says_why(bool? answer, string expected)
    {
        (Alerts.Answer, Alerts.CanForward) = (new(1, [Failing(Forwarding.Ready)]), answer);
        var layout = Show();

        Open(layout).WaitForElements("[role=menuitem]").Last().Click();
        Answer(layout, "Tell people");

        layout.WaitForAssertion(() => Assert.Contains(expected, layout.FindComponent<MudSnackbarProvider>().Markup));
    }

    [Fact]
    public void Cancelling_tells_nobody()
    {
        Alerts.Answer = new(1, [Failing(Forwarding.Ready)]);
        var layout = Show();

        Open(layout).WaitForElements("[role=menuitem]").Last().Click();
        Answer(layout, "Cancel");

        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll("[role=dialog]")));
        Assert.Equal(["list"], Alerts.Calls);
    }

    private static void Answer(IRenderedComponent<MainLayout> layout, string button)
    {
        layout.WaitForAssertion(() => Assert.Contains("You can’t undo this", layout.Markup));
        layout.InvokeAsync(() => layout.FindAll("[role=dialog] button").Single(b => b.TextContent.Trim() == button).Click());
    }

    [Theory]
    [InlineData(Forwarding.SourceFailing, "You can tell people once they’re working.")]
    [InlineData(Forwarding.NobodyToTell, "Nobody needs telling now.")]
    [InlineData(Forwarding.Done, "have been told")]
    public void Nobody_can_be_told_unless_the_shop_is_working(Forwarding forwarding, string expected)
    {
        Alerts.Answer = new(1, [Failing(forwarding)]);

        var tray = Open(Show());

        tray.WaitForAssertion(() => Assert.Contains(expected, tray.Markup));
        Assert.DoesNotContain("Tell people watching", tray.Markup);
    }

    [Fact]
    public void Failing_product_says_what_to_check_and_opens_it()
    {
        var failing = new AlertSummary(Guid.NewGuid(), AlertType.ProductFailing, Guid.NewGuid(), "Kettle", "Amazon", null, false, 0, Today, Read: false);
        Alerts.Answer = new(1, [failing]);

        var item = Open(Show()).WaitForElement($"a[href='products/{failing.WatchId}']");

        Assert.Contains("hasn’t been able to get a price at Amazon", item.TextContent);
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
