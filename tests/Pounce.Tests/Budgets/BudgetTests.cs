using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Pounce.Api.Alerts;
using Pounce.Api.Budgets;
using Pounce.Api.Products;
using Pounce.Core.Data;
using Pounce.Core.Sources;
using Pounce.Tests.Data;
using Pounce.Tests.Sources;

namespace Pounce.Tests.Budgets;

public sealed class PostgresBudgetTests(ApiFactory factory, PostgresTestDatabase database)
    : BudgetTests(factory, database), IClassFixture<ApiFactory>, IClassFixture<PostgresTestDatabase>;

public sealed class DsqlBudgetTests(ApiFactory factory, DsqlTestDatabase database)
    : BudgetTests(factory, database), IClassFixture<ApiFactory>, IClassFixture<DsqlTestDatabase>;

public abstract class BudgetTests(ApiFactory factory, TestDatabase database) : IAsyncLifetime
{
    private static readonly ListingRef Kettle = new(new ShopRef("shop"), "kettle");
    private static readonly PriceResult.Found Price = new(20, "GBP", Condition.New);

    private readonly Clock _clock = new() { Now = new(2030, 1, 31, 9, 0, 0, TimeSpan.Zero) };
    private readonly FakePriceSource _paid = new("paid", Price) { CostPerRequest = 1, MonthlyRequests = 1000, FreeRequests = 2 };
    private readonly FakePriceSource _free = new("free", Price);
    private readonly FakeSearch _search = new(_ => []) { CostPerRequest = 1 };

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => new(database.EmptyAsync());

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("Member")]
    [InlineData("Admin")]
    public async Task Only_owners_can_see_or_change_it(string role)
    {
        using var client = Client(role: role);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/budget", Stop)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/budget", new { limit = 50 }, Stop)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/budget/pause", new { paused = true }, Stop)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/budget/changes/{Guid.NewGuid()}/undo", null, Stop)).StatusCode);
        Assert.Equal((10m, false), await StateAsync());
    }

    [Fact]
    public async Task Starts_at_ten_pounds_with_nothing_spent()
    {
        var budget = await ShowAsync();

        Assert.Equal((10m, null, 0m, false), (budget.Limit, budget.NextLimit, budget.Spent, budget.Paused));
        Assert.Equal(new DateOnly(2030, 2, 1), budget.ResetsOn);
        Assert.Empty(budget.History);
    }

    [Fact]
    public async Task Shows_what_has_been_spent_and_each_paid_sources_requests()
    {
        for (var i = 0; i < 5; i++) await CheckAsync();

        var budget = await ShowAsync();

        // Two of the five were free.
        Assert.Equal(3m, budget.Spent);
        Assert.Contains(new SourceRequests("paid", 5, 1000, 2, new DateOnly(2030, 2, 1)), budget.Sources);
        Assert.DoesNotContain(budget.Sources, source => source.Name == "free");
    }

    [Fact]
    public async Task Higher_limit_waits_a_minute_before_any_of_it_can_be_spent()
    {
        await SetAsync(3);
        await SetAsync(5);
        Assert.Equal(5, await SpendAllAsync());

        var waiting = await ShowAsync();
        Assert.Equal((3m, 5m, _clock.Now.AddMinutes(1)), (waiting.Limit, waiting.NextLimit, waiting.NextLimitStartsAt));

        _clock.Now = _clock.Now.AddSeconds(59);
        Assert.Equal(0, await SpendAllAsync());
        _clock.Now = _clock.Now.AddSeconds(1);
        Assert.Equal(2, await SpendAllAsync());
        Assert.Equal((5m, null), ((await ShowAsync()).Limit, (await ShowAsync()).NextLimit));
    }

    [Fact]
    public async Task Raising_it_twice_does_not_skip_the_wait()
    {
        await SetAsync(20);
        _clock.Now = _clock.Now.AddSeconds(30);
        await SetAsync(30);
        _clock.Now = _clock.Now.AddSeconds(59);

        Assert.Equal(10m, (await ShowAsync()).Limit);
    }

    [Fact]
    public async Task Lower_limit_applies_at_once_even_below_what_is_spent()
    {
        for (var i = 0; i < 5; i++) await CheckAsync();
        await SetAsync(1);

        Assert.IsType<PriceResult.RateLimited>(await CheckAsync());
        Assert.Equal(5, _paid.Asked.Count);
        Assert.Equal((1m, 3m), ((await ShowAsync()).Limit, (await ShowAsync()).Spent));
    }

    [Fact]
    public async Task No_budget_still_allows_the_free_requests()
    {
        await SetAsync(0);

        Assert.Equal(2, await SpendAllAsync());
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("100.01")]
    [InlineData("5.001")]
    public async Task Unlikely_limits_are_refused(string limit)
    {
        using var client = Client();

        var answer = await client.PutAsJsonAsync("/api/budget", new { limit = decimal.Parse(limit, System.Globalization.CultureInfo.InvariantCulture) }, Stop);

        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.Contains("Enter an amount from £0 to £100", System.Text.RegularExpressions.Regex.Unescape(await answer.Content.ReadAsStringAsync(Stop)));
        Assert.Empty((await ShowAsync()).History);
    }

    [Fact]
    public async Task Pausing_stops_checks_and_searches_that_can_cost_money_including_free_requests()
    {
        await PauseAsync(true);

        Assert.IsType<PriceResult.RateLimited>(await CheckAsync());
        Assert.Equal("An Owner has paused searches for this shop",
            (await Sources().SearchAsync("search", new ProductQuery("kettle"), new ShopRef("shop"), Stop)).Problem);
        Assert.IsType<PriceResult.Found>(await CheckAsync("free"));
        Assert.Empty(_paid.Asked);
        Assert.Empty(_search.Asked);
        await using (var connected = await database.ConnectAsync(Stop)) Assert.False(await connected.SourceUsage.AnyAsync(Stop));

        await PauseAsync(false);
        Assert.IsType<PriceResult.Found>(await CheckAsync());
    }

    [Fact]
    public async Task Everyone_sees_that_checks_are_paused_but_only_for_products_that_need_them()
    {
        await WatchAsync("Paid kettle", "paid");
        await WatchAsync("Typed-in kettle", "free");
        await PauseAsync(true);

        using var member = Client(role: "Member");
        var watches = (await member.GetFromJsonAsync<List<WatchSummary>>("/api/product-watches", Stop))!;

        Assert.Equal([("Paid kettle", WatchStatus.ChecksPaused), ("Typed-in kettle", WatchStatus.Waiting)], watches.Select(watch => (watch.Name, watch.Status)));
        var details = await member.GetFromJsonAsync<WatchDetails>($"/api/product-watches/{watches[0].Id}", Stop);
        Assert.Equal(WatchStatus.ChecksPaused, details!.Summary.Status);
    }

    [Fact]
    public async Task History_keeps_every_change_and_who_made_it()
    {
        await SetAsync(15);
        _clock.Now = _clock.Now.AddMinutes(5);
        await PauseAsync(true, person: "person-2");

        var history = (await ShowAsync()).History;

        Assert.Equal(
            [(false, 15m, 15m, false, true, false), (true, 10m, 15m, false, false, false)],
            history.Select(c => (c.ByYou, c.OldLimit, c.NewLimit, c.WasPaused, c.IsPaused, c.IsUndo)));
        Assert.Equal(_clock.Now, history[0].ChangedAt);
    }

    [Fact]
    public async Task Saving_the_same_thing_again_changes_nothing()
    {
        await SetAsync(20);
        _clock.Now = _clock.Now.AddSeconds(30);

        Assert.Null(await SetAsync(20));
        Assert.Null(await PauseAsync(false));

        var budget = await ShowAsync();
        Assert.Single(budget.History);
        Assert.Equal(_clock.Now.AddSeconds(30), budget.NextLimitStartsAt);
    }

    [Fact]
    public async Task Undoing_a_raise_means_none_of_it_is_ever_spent()
    {
        var raised = await SetAsync(50);
        _clock.Now = _clock.Now.AddSeconds(59);

        Assert.Equal(HttpStatusCode.NoContent, await UndoAsync(raised));
        // Asking again is safe, because the first answer may have been lost.
        Assert.Equal(HttpStatusCode.NoContent, await UndoAsync(raised));

        _clock.Now = _clock.Now.AddMinutes(5);
        var budget = await ShowAsync();
        Assert.Equal((10m, null), (budget.Limit, budget.NextLimit));
        Assert.Equal([(50m, 10m, true), (10m, 50m, false)], budget.History.Select(c => (c.OldLimit, c.NewLimit, c.IsUndo)));
    }

    [Fact]
    public async Task Pausing_and_lowering_can_be_undone()
    {
        Assert.Equal(HttpStatusCode.NoContent, await UndoAsync(await PauseAsync(true)));
        Assert.Equal((10m, false), await StateAsync());

        Assert.Equal(HttpStatusCode.NoContent, await UndoAsync(await SetAsync(2)));
        _clock.Now = _clock.Now.AddMinutes(1);
        Assert.Equal((10m, false), await StateAsync());
    }

    [Fact]
    public async Task Undo_is_refused_after_a_minute()
    {
        var raised = await SetAsync(50);
        _clock.Now = _clock.Now.AddMinutes(1);

        Assert.Equal(HttpStatusCode.Conflict, await UndoAsync(raised));
        Assert.Equal((50m, false), await StateAsync());
    }

    [Fact]
    public async Task Undo_is_refused_if_the_budget_changed_since_or_someone_else_made_the_change()
    {
        var first = await SetAsync(50);
        Assert.Equal(HttpStatusCode.NotFound, await UndoAsync(first, person: "person-2"));
        await PauseAsync(true, person: "person-2");

        Assert.Equal(HttpStatusCode.Conflict, await UndoAsync(first));
        Assert.Equal(HttpStatusCode.NotFound, await UndoAsync(Guid.NewGuid()));
        Assert.Equal(2, (await ShowAsync()).History.Count);
    }

    [Fact]
    public async Task Undo_needs_their_role_to_still_be_owner()
    {
        var raised = await SetAsync(50);

        using var demoted = Client(role: "Admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await demoted.PostAsync($"/api/budget/changes/{raised}/undo", null, Stop)).StatusCode);
    }

    [Fact]
    public async Task Changes_at_the_same_time_all_count_and_follow_on_from_each_other()
    {
        await Task.WhenAll(Enumerable.Range(1, 8).Select(limit => SetAsync(limit)));

        await using var connected = await database.ConnectAsync(Stop);
        var changes = await connected.BudgetChanges.ToListAsync(Stop);
        Assert.Equal(8, changes.Count);
        // Every old value is the starting one or something another change set, and none was used twice.
        Assert.Equal(8, changes.Select(c => c.OldLimitGbp).Distinct().Count());
        Assert.Single(changes, c => c.OldLimitGbp == 10);
    }

    [Fact]
    public async Task Owners_are_told_once_at_80_percent_and_once_when_it_runs_out()
    {
        // Two free requests, then £7 of the £10.
        for (var i = 0; i < 9; i++) await CheckAsync();
        Assert.Empty(await AlertsAsync());

        await CheckAsync();
        Assert.Equal([AlertType.BudgetNearlyUsedUp], await AlertsAsync());
        await CheckAsync();
        Assert.Equal([AlertType.BudgetNearlyUsedUp], await AlertsAsync());

        await SpendAllAsync();
        await CheckAsync();
        Assert.Equal([AlertType.BudgetNearlyUsedUp, AlertType.BudgetUsedUp], await AlertsAsync());
        // Refused requests still don't count.
        Assert.Equal(12, (await ShowAsync()).Sources.Single(source => source.Name == "paid").Used);
    }

    [Fact]
    public async Task Owners_are_told_again_next_month()
    {
        await SpendAllAsync();
        _clock.Now = _clock.Now.AddDays(1);
        await SpendAllAsync();

        Assert.Equal(
            [AlertType.BudgetNearlyUsedUp, AlertType.BudgetUsedUp, AlertType.BudgetNearlyUsedUp, AlertType.BudgetUsedUp], await AlertsAsync());
    }

    [Fact]
    public async Task Owners_are_told_again_after_the_limit_changes_but_not_while_a_raise_waits()
    {
        await SpendAllAsync();
        _clock.Now = _clock.Now.AddMinutes(1);
        await SetAsync(20);
        _clock.Now = _clock.Now.AddSeconds(30);
        await CheckAsync();
        Assert.Equal(2, (await AlertsAsync()).Count);

        _clock.Now = _clock.Now.AddSeconds(30);
        await SpendAllAsync();
        Assert.Equal([AlertType.BudgetNearlyUsedUp, AlertType.BudgetUsedUp], (await AlertsAsync()).Skip(2));

        _clock.Now = _clock.Now.AddMinutes(1);
        await PauseAsync(true);
        await PauseAsync(false);
        await CheckAsync();
        Assert.Equal(4, (await AlertsAsync()).Count);

        await SetAsync(5);
        await CheckAsync();
        await CheckAsync();
        Assert.Equal([AlertType.BudgetUsedUp], (await AlertsAsync()).Skip(4));
    }

    [Fact]
    public async Task Budget_of_nothing_is_not_news()
    {
        await SetAsync(0);
        await SpendAllAsync();

        Assert.Empty(await AlertsAsync());
    }

    [Fact]
    public async Task Requests_at_the_same_time_only_tell_owners_once()
    {
        for (var i = 0; i < 9; i++) await CheckAsync();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => CheckAsync()));

        Assert.Equal([AlertType.BudgetNearlyUsedUp, AlertType.BudgetUsedUp], await AlertsAsync());
    }

    [Fact]
    public async Task Only_owners_see_the_alert()
    {
        await SpendAllAsync();
        using var owner = Client();
        using var admin = Client("person-2", "Admin");

        var alerts = (await owner.GetFromJsonAsync<AlertList>("/api/alerts", Stop))!;
        Assert.Equal((2, AlertType.BudgetUsedUp, null, ""), (alerts.Unread, alerts.Latest[0].Type, alerts.Latest[0].WatchId, alerts.Latest[0].Shop));
        Assert.Empty((await admin.GetFromJsonAsync<AlertList>("/api/alerts", Stop))!.Latest);
    }

    [Fact]
    public async Task Owners_are_told_once_when_checks_stop_and_once_when_searches_do()
    {
        // Checks may use 8 of the 10.
        _search.MonthlyRequests = 10;
        _search.CostPerRequest = 0;
        for (var i = 0; i < 7; i++) await SearchAsync();
        Assert.Empty(await RequestAlertsAsync());

        await SearchAsync();
        await SearchAsync();
        Assert.Equal([AlertType.RequestsNearlyUsedUp], await RequestAlertsAsync());

        for (var i = 0; i < 3; i++) await SearchAsync();
        Assert.Equal([AlertType.RequestsNearlyUsedUp, AlertType.RequestsUsedUp], await RequestAlertsAsync());

        // The next billing period starts on 1 February.
        _clock.Now = _clock.Now.AddDays(1);
        for (var i = 0; i < 8; i++) await SearchAsync();
        Assert.Equal([AlertType.RequestsNearlyUsedUp, AlertType.RequestsUsedUp, AlertType.RequestsNearlyUsedUp], await RequestAlertsAsync());
    }

    [Fact]
    public async Task Request_that_the_budget_refuses_does_not_say_requests_have_run_out()
    {
        _search.MonthlyRequests = 10;
        await SetAsync(7);
        for (var i = 0; i < 9; i++) await SearchAsync();

        Assert.Empty(await RequestAlertsAsync());
        Assert.Contains(AlertType.BudgetUsedUp, await AlertsAsync());
    }

    [Fact]
    public async Task Searches_at_the_same_time_only_tell_owners_once()
    {
        _search.MonthlyRequests = 10;
        _search.CostPerRequest = 0;
        for (var i = 0; i < 7; i++) await SearchAsync();

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => SearchAsync()));

        Assert.Equal([AlertType.RequestsNearlyUsedUp, AlertType.RequestsUsedUp], await RequestAlertsAsync());
    }

    private Task SearchAsync() => Sources().SearchAsync("search", new ProductQuery("kettle"), new ShopRef("shop"), Stop);

    private async Task<List<AlertType>> RequestAlertsAsync()
    {
        await using var connected = await database.ConnectAsync(Stop);
        var alerts = await connected.Alerts.Where(alert => alert.Source != null).OrderBy(alert => alert.CreatedAt).ThenBy(alert => alert.Type).ToListAsync(Stop);
        Assert.All(alerts, alert => Assert.Equal((null, null, "search"), (alert.OwnerId, alert.WatchId, alert.Source)));
        return [.. alerts.Select(alert => alert.Type)];
    }

    private async Task<List<AlertType>> AlertsAsync()
    {
        await using var connected = await database.ConnectAsync(Stop);
        var alerts = await connected.Alerts.OrderBy(alert => alert.CreatedAt).ThenBy(alert => alert.Type).ToListAsync(Stop);
        Assert.All(alerts, alert => Assert.Equal((null, null, null), (alert.OwnerId, alert.WatchId, alert.Source)));
        return [.. alerts.Select(alert => alert.Type)];
    }

    private Task<PriceResult> CheckAsync(string source = "paid") => Sources().GetPriceAsync(source, Kettle, Stop);

    /// <returns>How many requests were made before Pounce refused.</returns>
    private async Task<int> SpendAllAsync()
    {
        var made = 0;
        while (made < 100 && await CheckAsync() is PriceResult.Found) made++;
        return made;
    }

    private PriceSources Sources() => new([_paid, _free, _search], database, _clock, NullLogger<PriceSources>.Instance);

    private HttpClient Client(string person = "person-1", string role = "Owner")
    {
        var app = factory.WithWebHostBuilder(host => host.ConfigureTestServices(services => services
            .AddSingleton<IPounceDatabase>(database).AddSingleton<TimeProvider>(_clock).AddSingleton<IPriceSources>(Sources())));
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", ApiFactory.Token([role], person: person));
        return client;
    }

    private async Task<BudgetDetails> ShowAsync()
    {
        using var client = Client();
        return (await client.GetFromJsonAsync<BudgetDetails>("/api/budget", Stop))!;
    }

    private async Task<(decimal, bool)> StateAsync()
    {
        var budget = await ShowAsync();
        return (budget.Limit, budget.Paused);
    }

    private async Task<Guid?> SetAsync(decimal limit)
    {
        using var client = Client();
        return await ChangedAsync(await client.PutAsJsonAsync("/api/budget", new { limit }, Stop));
    }

    private async Task<Guid?> PauseAsync(bool paused, string person = "person-1")
    {
        using var client = Client(person);
        return await ChangedAsync(await client.PostAsJsonAsync("/api/budget/pause", new { paused }, Stop));
    }

    private static async Task<Guid?> ChangedAsync(HttpResponseMessage answer)
    {
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        return (await answer.Content.ReadFromJsonAsync<BudgetChanged>(Stop))!.UndoId;
    }

    private async Task<HttpStatusCode> UndoAsync(Guid? change, string person = "person-1")
    {
        using var client = Client(person);
        return (await client.PostAsync($"/api/budget/changes/{change}/undo", null, Stop)).StatusCode;
    }

    private async Task WatchAsync(string name, string source)
    {
        await using var connected = await database.ConnectAsync(Stop);
        var owner = await connected.Users.SingleOrDefaultAsync(user => user.LoginId == "person-1", Stop);
        if (owner is null) connected.Add(owner = new User { LoginId = "person-1" });
        var shop = new Shop { Name = "Test shop", Source = source, ExternalId = "shop" };
        var listing = new Listing { Shop = shop, ShopId = shop.Id, Source = source, ExternalId = name };
        var watch = new ProductWatch { OwnerId = owner.Id, Name = name, TargetPrice = 1, CreatedAt = _clock.Now, ExpiresAt = _clock.Now.AddDays(90) };
        connected.AddRange(shop, listing, watch, new WatchListing { OwnerId = owner.Id, WatchId = watch.Id, ListingId = listing.Id });
        await connected.SaveChangesAsync(Stop);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
