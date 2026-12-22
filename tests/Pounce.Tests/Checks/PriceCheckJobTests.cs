using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Pounce.Core.Checks;
using Pounce.Core.Data;
using Pounce.Core.Sources;
using Pounce.Tests.Data;
using Pounce.Tests.Sources;

namespace Pounce.Tests.Checks;

public sealed class PostgresPriceCheckJobTests(PostgresTestDatabase database)
    : PriceCheckJobTests(database), IClassFixture<PostgresTestDatabase>;

public sealed class DsqlPriceCheckJobTests(DsqlTestDatabase database)
    : PriceCheckJobTests(database), IClassFixture<DsqlTestDatabase>;

public abstract class PriceCheckJobTests(TestDatabase database) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 9, 5, 0, TimeSpan.Zero);
    private static readonly PriceResult.Found Price = new(249.99m, "GBP", Condition.New, Delivery: 0, InStock: true, Seller: "Currys");

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => new(database.EmptyAsync());
    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Due_listing_gets_a_price_and_waits_a_day()
    {
        var listing = await AddAsync("1", due: Now.AddMinutes(-5));
        var source = new FakePriceSource("test", Price);

        await RunAsync(source);

        Assert.Equal([new ListingRef(new ShopRef("shop"), "1")], source.Asked);
        var (saved, prices) = await ReadAsync(listing);
        var point = Assert.Single(prices);
        Assert.Equal(
            (Now, 249.99m, "GBP", (decimal?)0, (bool?)true, Condition.New, "Currys"),
            (point.CheckedAt, point.Price, point.Currency, point.Delivery, point.InStock, point.Condition, point.Seller));
        Assert.Equal(Now, saved.LastCheckedAt);
        Assert.Equal(Now, saved.LastFoundAt);
        Assert.Equal(Now.AddMinutes(-5).AddDays(1), saved.NextCheckAt);
    }

    [Fact]
    public async Task Only_due_listings_are_checked()
    {
        await AddAsync("later", due: Now.AddMinutes(1));
        await AddAsync("never", due: null);
        await AddAsync("closed shop", due: Now, enabled: false);
        await AddAsync("other source", due: Now, sourceKey: "not set up");
        var source = new FakePriceSource("test", Price);

        await RunAsync(source);

        Assert.Empty(source.Asked);
    }

    [Fact]
    public async Task Listing_is_only_checked_while_someone_is_watching_it()
    {
        await AddAsync("everyone stopped", due: Now, stopped: [true, true]);
        await AddAsync("one still watching", due: Now, stopped: [true, false]);
        await using (var connected = await database.ConnectAsync(Stop))
        {
            var shop = await connected.Shops.SingleAsync(Stop);
            connected.Add(new Listing { ShopId = shop.Id, Source = "test", ExternalId = "never watched", NextCheckAt = Now });
            await connected.SaveChangesAsync(Stop);
        }
        var source = new FakePriceSource("test", Price);

        await RunAsync(source);

        Assert.Equal("one still watching", Assert.Single(source.Asked).ExternalId);
    }

    [Fact]
    public async Task Expired_watch_is_not_checked()
    {
        var id = await AddAsync("expired", due: Now);
        await using (var connected = await database.ConnectAsync(Stop))
            await connected.ProductWatches.ExecuteUpdateAsync(set => set.SetProperty(w => w.ExpiresAt, Now), Stop);
        var source = new FakePriceSource("test", Price);

        await RunAsync(source);

        Assert.Empty(source.Asked);
        // Still due, so it's checked in the next round once it's renewed.
        Assert.Equal(Now, (await ReadAsync(id)).Listing.NextCheckAt);
    }

    [Fact]
    public async Task Two_rounds_at_once_ask_for_each_price_once()
    {
        for (var i = 0; i < 10; i++) await AddAsync($"{i}", due: Now);
        // Waiting a moment gives both rounds the same list before either has finished it.
        var source = new FakePriceSource("test", async (_, token) =>
        {
            await Task.Delay(20, token);
            return Price;
        });

        await Task.WhenAll(RunAsync(source), RunAsync(source));

        await using var connected = await database.ConnectAsync(Stop);
        var saved = await connected.PricePoints.Select(price => price.ListingId).ToListAsync(Stop);
        Assert.Equal((10, 10), (saved.Count, saved.Distinct().Count()));
        Assert.Equal((10, 10), (source.Asked.Count, source.Asked.Distinct().Count()));
    }

    [Fact]
    public async Task Check_that_finds_nothing_is_not_repeated_until_its_next_turn()
    {
        var gone = await AddAsync("gone", due: Now);
        var failed = await AddAsync("failed", due: Now);
        var source = new FakePriceSource("test", (listing, _) => Task.FromResult<PriceResult>(
            listing.ExternalId == "gone" ? new PriceResult.NotFound() : new PriceResult.Failed("Closed")));

        await RunAsync(source);
        await RunAsync(source);

        Assert.Equal(2, source.Asked.Count);
        var (goneSaved, gonePrices) = await ReadAsync(gone);
        var (failedSaved, failedPrices) = await ReadAsync(failed);
        Assert.Empty(gonePrices);
        Assert.Empty(failedPrices);
        // "Not found" is a clear answer, and a failure isn't.
        Assert.Equal(Now, goneSaved.LastCheckedAt);
        Assert.Null(failedSaved.LastCheckedAt);
    }

    [Fact]
    public async Task Missing_listing_is_checked_weekly_after_three_days_and_daily_once_it_is_back()
    {
        var id = await AddAsync("1", due: Now);
        PriceResult answer = new PriceResult.NotFound();
        var source = new FakePriceSource("test", (_, _) => Task.FromResult(answer));

        // Rounds start a little early or late, and that mustn't add or remove a day.
        Assert.Equal(Now.AddDays(1), await CheckOnAsync(day: 0, secondsLate: 60));
        Assert.Equal(Now.AddDays(2), await CheckOnAsync(day: 1));
        Assert.Equal(Now.AddDays(3), await CheckOnAsync(day: 2, secondsLate: 60));
        Assert.Equal(Now.AddDays(10), await CheckOnAsync(day: 3));
        Assert.Equal(Now.AddDays(17), await CheckOnAsync(day: 10));
        // A failure says nothing either way.
        answer = new PriceResult.Failed("Closed");
        Assert.Equal(Now.AddDays(24), await CheckOnAsync(day: 17));

        answer = Price;
        Assert.Equal(Now.AddDays(25), await CheckOnAsync(day: 24));
        var (back, prices) = await ReadAsync(id);
        Assert.Null(back.NotFoundSince);
        Assert.Equal(Now.AddDays(24), back.LastFoundAt);
        Assert.Single(prices);

        async Task<DateTimeOffset?> CheckOnAsync(int day, int secondsLate = 0)
        {
            await Job(database, Now.AddDays(day).AddSeconds(secondsLate), source).RunAsync(Stop);
            return (await ReadAsync(id)).Listing.NextCheckAt;
        }
    }

    [Fact]
    public async Task Days_when_the_source_was_failing_do_not_count_as_missing()
    {
        var id = await AddAsync("1", due: Now);
        PriceResult answer = Price;
        var source = new FakePriceSource("test", (_, _) => Task.FromResult(answer));
        await Job(database, Now, source).RunAsync(Stop);

        answer = new PriceResult.RateLimited();
        for (var day = 1; day <= 5; day++) await Job(database, Now.AddDays(day), source).RunAsync(Stop);
        answer = new PriceResult.NotFound();
        await Job(database, Now.AddDays(6), source).RunAsync(Stop);

        var (listing, _) = await ReadAsync(id);
        Assert.Equal(Now.AddDays(7), listing.NextCheckAt);
        Assert.Equal((Now, Now.AddDays(6)), (listing.LastFoundAt, listing.NotFoundSince));
    }

    [Fact]
    public async Task Checks_stop_at_80_percent_of_the_limit_until_the_next_billing_period()
    {
        var source = new FakePriceSource("test", Price) { MonthlyRequests = 10, BillingDay = 14 };

        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => AskAsync(Now)));
        Assert.Equal((8, 12), (answers.Count(a => a is PriceResult.Found), answers.Count(a => a is PriceResult.RateLimited)));
        Assert.Equal(8, source.Asked.Count);

        Assert.IsType<PriceResult.RateLimited>(await AskAsync(new(2027, 1, 13, 23, 59, 59, TimeSpan.Zero)));
        Assert.IsType<PriceResult.Found>(await AskAsync(new(2027, 1, 14, 0, 0, 0, TimeSpan.Zero)));

        Task<PriceResult> AskAsync(DateTimeOffset now) =>
            Sources(database, now, source).GetPriceAsync("test", new ListingRef(new ShopRef("shop"), "1"), Stop);
    }

    [Fact]
    public async Task Paid_sources_share_one_monthly_budget_and_never_pass_it()
    {
        var one = new FakePriceSource("one", Price) { CostPerRequest = 0.6m, MonthlyRequests = 1000 };
        var two = new FakePriceSource("two", Price) { CostPerRequest = 0.6m };
        var free = new FakePriceSource("free", Price);

        var answers = await Task.WhenAll(Enumerable.Range(0, 24).Select(i => AskAsync(i % 2 == 0 ? "one" : "two", Now)));
        // £10 pays for 16 requests at 60p, with 40p left over.
        Assert.Equal((16, 8), (answers.Count(a => a is PriceResult.Found), answers.Count(a => a is PriceResult.RateLimited)));
        Assert.Equal(16, one.Asked.Count + two.Asked.Count);
        await using (var connected = await database.ConnectAsync(Stop))
        {
            Assert.Equal(9.6m, (await connected.BudgetUsage.SingleAsync(Stop)).SpentGbp);
            // Being refused for its cost mustn't use up one of the source's requests.
            Assert.Equal(16, await connected.SourceUsage.SumAsync(u => u.Requests, Stop));
        }

        Assert.IsType<PriceResult.Found>(await AskAsync("free", Now));
        Assert.IsType<PriceResult.Found>(await AskAsync("one", new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)));

        Task<PriceResult> AskAsync(string source, DateTimeOffset now) =>
            Sources(database, now, one, two, free).GetPriceAsync(source, new ListingRef(new ShopRef("shop"), "1"), Stop);
    }

    [Fact]
    public async Task Budget_only_pays_once_the_free_requests_are_used()
    {
        var source = new FakePriceSource("test", Price) { CostPerRequest = 0.01m, FreeRequests = 3 };
        var sources = Sources(database, Now, source);

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => sources.GetPriceAsync("test", new ListingRef(new ShopRef("shop"), "1"), Stop)));

        await using var connected = await database.ConnectAsync(Stop);
        Assert.Equal(5, (await connected.SourceUsage.SingleAsync(Stop)).Requests);
        Assert.Equal(0.02m, (await connected.BudgetUsage.SingleAsync(Stop)).SpentGbp);
    }

    [Fact]
    public async Task Budget_can_be_spent_exactly_but_one_request_cannot_cost_more()
    {
        var exact = new FakePriceSource("exact", Price) { CostPerRequest = 10 };
        var dear = new FakePriceSource("dear", Price) { CostPerRequest = 10.0001m };
        var sources = Sources(database, Now, exact, dear);

        Assert.IsType<PriceResult.RateLimited>(await sources.GetPriceAsync("dear", new ListingRef(new ShopRef("shop"), "1"), Stop));
        Assert.IsType<PriceResult.Found>(await sources.GetPriceAsync("exact", new ListingRef(new ShopRef("shop"), "1"), Stop));

        Assert.Empty(dear.Asked);
    }

    [Fact]
    public async Task Limit_too_small_to_share_allows_no_checks()
    {
        await AddAsync("1", due: Now);
        var source = new FakePriceSource("test", Price) { MonthlyRequests = 1 };

        await RunAsync(source);

        Assert.Empty(source.Asked);
    }

    [Fact]
    public async Task Price_that_cannot_be_saved_does_not_stop_the_round()
    {
        var bad = await AddAsync("bad", due: Now.AddMinutes(-1));
        var good = await AddAsync("good", due: Now);
        var source = new FakePriceSource("test", (listing, _) => Task.FromResult<PriceResult>(
            listing.ExternalId == "bad" ? Price with { Price = 99_999_999_999m } : Price));

        await RunAsync(source);

        Assert.Empty((await ReadAsync(bad)).Prices);
        Assert.Single((await ReadAsync(good)).Prices);
    }

    [Fact]
    public async Task Running_out_of_time_keeps_the_price_already_asked_for_and_leaves_the_rest_due()
    {
        var first = await AddAsync("first", due: Now.AddMinutes(-1));
        var second = await AddAsync("second", due: Now);
        using var time = new CancellationTokenSource();
        var source = new FakePriceSource("test", async (_, _) =>
        {
            await time.CancelAsync();
            return Price;
        });

        await Job(database, source).RunAsync(time.Token);

        Assert.Single((await ReadAsync(first)).Prices);
        Assert.Equal(Now, (await ReadAsync(second)).Listing.NextCheckAt);
        Assert.Single(source.Asked);
    }

    [Fact]
    public async Task Drop_of_more_than_half_is_checked_again_next_round_before_anyone_is_told()
    {
        var listing = await DroppedAsync(before: 100);
        var source = new FakePriceSource("test", Costs(49.99m));

        await RunAsync(source);
        var (waiting, prices) = await ReadAsync(listing);
        Assert.Equal(100, Assert.Single(prices).Price);
        Assert.Equal(Now.AddMinutes(30), waiting.NextCheckAt);
        Assert.Empty(await AlertsAsync());

        await Job(database, Now.AddHours(1), source).RunAsync(Stop);
        var (settled, after) = await ReadAsync(listing);
        Assert.Equal([49.99m, 100], after.Select(p => p.Price).Order());
        Assert.Equal(49.99m, Assert.Single(await AlertsAsync()).Price);
        // It keeps to its usual time of day.
        Assert.Equal((Now.AddMinutes(-5).AddDays(1), null), (settled.NextCheckAt, settled.DropDueAt));
        Assert.Equal(2, source.Asked.Count);
    }

    [Fact]
    public async Task Drop_that_was_a_mistake_is_never_saved_or_sent()
    {
        var listing = await DroppedAsync(before: 100);

        await RunAsync(new FakePriceSource("test", Costs(1)));
        await Job(database, Now.AddHours(1), new FakePriceSource("test", Costs(99))).RunAsync(Stop);

        Assert.Equal([99, 100], (await ReadAsync(listing)).Prices.Select(p => p.Price).Order());
        Assert.Empty(await AlertsAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recheck_that_gets_no_answer_waits_for_the_next_day(bool limited)
    {
        var listing = await DroppedAsync(before: 100);
        await RunAsync(new FakePriceSource("test", Costs(40)));

        await Job(database, Now.AddHours(1), new FakePriceSource("test", limited ? new PriceResult.RateLimited() : new PriceResult.Failed("Closed"))).RunAsync(Stop);
        Assert.Empty(await AlertsAsync());
        Assert.Equal(Now.AddMinutes(-5).AddDays(1), (await ReadAsync(listing)).Listing.NextCheckAt);

        await Job(database, Now.AddDays(1), new FakePriceSource("test", Costs(40))).RunAsync(Stop);
        Assert.Single(await AlertsAsync());
        Assert.Equal(Now.AddMinutes(-5).AddDays(2), (await ReadAsync(listing)).Listing.NextCheckAt);
    }

    [Theory]
    [InlineData("exactly half", 100, 50, 60, 1)]
    [InlineData("no price before", null, 10, 60, 1)]
    [InlineData("nobody's target is reached", 100, 40, 30, 0)]
    public async Task Other_prices_are_saved_straight_away(string when, int? before, int price, int target, int alerts)
    {
        var listing = await DroppedAsync(before, target);

        await RunAsync(new FakePriceSource("test", Costs(price)));

        var (saved, prices) = await ReadAsync(listing);
        Assert.True(prices.Any(p => p.Price == price), when);
        Assert.Equal(alerts, (await AlertsAsync()).Count);
        Assert.Equal(Now.AddMinutes(-5).AddDays(1), saved.NextCheckAt);
    }

    private static PriceResult.Found Costs(decimal price) => new(price, "GBP", Condition.New, Delivery: 0, InStock: true);

    private async Task<Guid> DroppedAsync(decimal? before, decimal target = 60)
    {
        var listing = await AddAsync("1", due: Now.AddMinutes(-5));
        await using var connected = await database.ConnectAsync(Stop);
        await connected.ProductWatches.ExecuteUpdateAsync(set => set.SetProperty(w => w.TargetPrice, target).SetProperty(w => w.CreatedAt, Now.AddDays(-5)), Stop);
        if (before is { } price)
            connected.Add(new PricePoint { ListingId = listing, CheckedAt = Now.AddDays(-1), Price = price, Currency = "GBP", Delivery = 0, Condition = Condition.New });
        await connected.SaveChangesAsync(Stop);
        return listing;
    }

    private async Task<List<Alert>> AlertsAsync()
    {
        await using var connected = await database.ConnectAsync(Stop);
        return await connected.Alerts.ToListAsync(Stop);
    }

    private static PriceCheckJob Job(IPounceDatabase database, IPriceSource source) => Job(database, Now, source);

    private static PriceCheckJob Job(IPounceDatabase database, DateTimeOffset now, IPriceSource source) =>
        new(Sources(database, now, source), database, new StoppedClock(now), NullLogger<PriceCheckJob>.Instance);

    private static PriceSources Sources(IPounceDatabase database, DateTimeOffset now, params IPriceSource[] sources) =>
        new(sources, database, new StoppedClock(now), NullLogger<PriceSources>.Instance);

    private Task RunAsync(IPriceSource source) => Job(database, source).RunAsync(Stop);

    private async Task<Guid> AddAsync(string externalId, DateTimeOffset? due, bool enabled = true, string sourceKey = "test", params bool[] stopped)
    {
        await using var connected = await database.ConnectAsync(Stop);
        var shopId = enabled ? "shop" : "closed";
        var shop = await connected.Shops.SingleOrDefaultAsync(s => s.Source == sourceKey && s.ExternalId == shopId, Stop)
            ?? new Shop { Name = "Test shop", Source = sourceKey, ExternalId = shopId, Enabled = enabled };
        var listing = new Listing { Shop = shop, ShopId = shop.Id, Source = sourceKey, ExternalId = externalId, NextCheckAt = due };
        if (connected.Entry(shop).State == EntityState.Detached) connected.Add(shop);
        connected.Add(listing);
        // Nobody has their checks stopped unless the test says so.
        foreach (var isStopped in stopped is [] ? [false] : stopped)
        {
            var owner = new User { LoginId = $"{Guid.NewGuid()}" };
            var watch = new ProductWatch
            {
                OwnerId = owner.Id,
                Name = externalId,
                TargetPrice = 1,
                CreatedAt = Now,
                ExpiresAt = Now.AddDays(90),
                StoppedAt = isStopped ? Now : null,
            };
            connected.AddRange(owner, watch, new WatchListing { OwnerId = owner.Id, WatchId = watch.Id, ListingId = listing.Id });
        }
        await connected.SaveChangesAsync(Stop);
        return listing.Id;
    }

    private async Task<(Listing Listing, List<PricePoint> Prices)> ReadAsync(Guid id)
    {
        await using var connected = await database.ConnectAsync(Stop);
        return (await connected.Listings.SingleAsync(l => l.Id == id, Stop), await connected.PricePoints.Where(p => p.ListingId == id).ToListAsync(Stop));
    }

    private sealed class StoppedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

public class PriceCheckRoundTests
{
    [Fact]
    public async Task Round_with_no_sources_is_one_trace_and_needs_no_database()
    {
        var rounds = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Pounce",
            Sample = (ref _) => ActivitySamplingResult.AllData,
            ActivityStopped = rounds.Add,
        };
        ActivitySource.AddActivityListener(listener);
        using var test = new Activity("test").Start();

        // Manual entry is a source, but nothing can check it.
        await new PriceCheckJob(new PriceSources([new ManualEntry()], new NoDatabase(), TimeProvider.System, NullLogger<PriceSources>.Instance), new NoDatabase(),
            TimeProvider.System, NullLogger<PriceCheckJob>.Instance).RunAsync(TestContext.Current.CancellationToken);

        Assert.Single(rounds, r => r.OperationName == "price check round" && r.TraceId == test.TraceId);
    }

    [Theory]
    [InlineData("2026-12-18T09:00Z", "2026-12-18T09:00Z", 1, "2026-12-19T09:00Z")]
    [InlineData("2026-12-18T09:00Z", "2026-12-18T09:14Z", 1, "2026-12-19T09:00Z")]
    [InlineData("2026-12-18T09:00Z", "2026-12-21T10:00Z", 1, "2026-12-22T09:00Z")]
    [InlineData("2026-12-18T09:00Z", "2026-12-18T09:14Z", 7, "2026-12-25T09:00Z")]
    [InlineData("2026-12-18T09:00Z", "2026-12-21T10:00Z", 7, "2026-12-28T09:00Z")]
    public void Next_check_keeps_to_the_same_time_of_day(string due, string now, int days, string expected) =>
        Assert.Equal(At(expected), PriceCheckJob.NextCheck(At(due), At(now), TimeSpan.FromDays(days)));

    private static DateTimeOffset At(string time) => DateTimeOffset.Parse(time, System.Globalization.CultureInfo.InvariantCulture);
}

internal sealed class NoDatabase : IPounceDatabase
{
    public Task<PounceContext> ConnectAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Not needed");
}
