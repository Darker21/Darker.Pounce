using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Pounce.Core.Checks;
using Pounce.Core.Data;
using Pounce.Core.Sources;
using Pounce.Tests.Data;
using Pounce.Tests.Sources;

namespace Pounce.Tests.Alerts;

public sealed class PostgresTargetPriceRuleTests(PostgresTestDatabase database)
    : TargetPriceRuleTests(database), IClassFixture<PostgresTestDatabase>;

public sealed class DsqlTargetPriceRuleTests(DsqlTestDatabase database)
    : TargetPriceRuleTests(database), IClassFixture<DsqlTestDatabase>;

/// <summary>Runs whole rounds of checks, because an alert is only useful if a round saves it. Every target is £20.</summary>
public abstract class TargetPriceRuleTests(TestDatabase database) : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2030, 1, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly Shop _shop = new() { Name = "Shop", Source = "test", ExternalId = "shop" };

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.EmptyAsync();
        await SaveAsync(_shop);
    }

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("above the target", "20.01", "")]
    [InlineData("exactly the target", "20", "20")]
    [InlineData("stays the same", "19 19 19", "19")]
    [InlineData("falls further", "19 18", "19 18")]
    [InlineData("rises a little, but stays below", "18 19 18", "18")]
    [InlineData("rises above and drops back", "19 21 19", "19 19")]
    [InlineData("checks missed, then the same", "19 - - - 19", "19")]
    public async Task Alerts_once_until_it_rises_and_drops_back_or_falls_further(string when, string prices, string expected)
    {
        var watch = await WatchAsync("kettle");

        var day = 0;
        foreach (var price in prices.Split(' ')) await CheckAsync(day++, ("kettle", price == "-" ? null : decimal.Parse(price)));

        var alerts = await AlertsAsync(watch);
        Assert.True(expected == string.Join(" ", alerts.Select(a => $"{a.Price:0.##}")), when);
    }

    [Fact]
    public async Task Second_shop_below_the_target_is_not_another_alert()
    {
        var watch = await WatchAsync("cheap", "dearer");
        await CheckAsync(0, ("cheap", 18), ("dearer", 25));

        await CheckAsync(1, ("dearer", 19));
        Assert.Single(await AlertsAsync(watch));

        await CheckAsync(1, ("dearer", 17));
        Assert.Equal([18, 17], (await AlertsAsync(watch)).Select(a => a.Price));
    }

    [Fact]
    public async Task Old_price_at_a_shop_that_lost_it_does_not_hide_a_new_drop()
    {
        var watch = await WatchAsync("lost", "other");
        await CheckAsync(0, ("lost", 15), ("other", 25));

        await CheckAsync(5, ("lost", null), ("other", 19));

        Assert.Equal([15, 19], (await AlertsAsync(watch)).Select(a => a.Price));
    }

    [Fact]
    public async Task Each_person_is_alerted_for_their_own_target_and_pack_size()
    {
        var mine = await WatchAsync("cans");
        var pack = await WatchAsync(watch => { }, packSize: 2, "cans");
        var lower = await WatchAsync(watch => watch.TargetPrice = 10, packSize: 1, "cans");
        await WatchAsync(watch => watch.StoppedAt = Start, packSize: 1, "cans");
        await WatchAsync(watch => watch.ExpiresAt = Start, packSize: 1, "cans");

        await CheckAsync(0, ("cans", 18));

        await using var connected = await database.ConnectAsync(Stop);
        var alerts = await connected.Alerts.ToListAsync(Stop);
        Assert.Equal(
            new[] { (mine.OwnerId, mine.Id, 18m), (pack.OwnerId, pack.Id, 9m) }.OrderBy(a => a.Id),
            alerts.Select(a => (a.OwnerId!.Value, WatchId: a.WatchId!.Value, a.Price!.Value)).OrderBy(a => a.WatchId));
        Assert.All(alerts, alert => Assert.Equal((Start, null), (alert.CreatedAt, alert.ReadAt)));
        Assert.Empty(await AlertsAsync(lower));
    }

    [Fact]
    public async Task Unknown_delivery_still_alerts_and_says_so()
    {
        var watch = await WatchAsync("kettle");

        await CheckAsync(0, new PriceResult.Found(19, "GBP", Condition.New));

        Assert.False(Assert.Single(await AlertsAsync(watch)).IncludesDelivery);
    }

    [Fact]
    public async Task Sold_out_never_alerts_and_coming_back_does()
    {
        var watch = await WatchAsync("kettle");
        await CheckAsync(0, new PriceResult.Found(19, "GBP", Condition.New, Delivery: 0, InStock: false));
        Assert.Empty(await AlertsAsync(watch));

        await CheckAsync(1, new PriceResult.Found(19, "GBP", Condition.New, Delivery: 0, InStock: true));
        await CheckAsync(2, new PriceResult.Found(19, "GBP", Condition.New, Delivery: 0, InStock: false));
        await CheckAsync(3, new PriceResult.Found(19, "GBP", Condition.New, Delivery: 0, InStock: true));

        Assert.Equal(2, (await AlertsAsync(watch)).Count);
    }

    [Fact]
    public async Task Renewing_starts_again()
    {
        var watch = await WatchAsync("kettle");
        await CheckAsync(0, ("kettle", 19));
        await SaveAsync(new WatchPause { OwnerId = watch.OwnerId, WatchId = watch.Id, PausedAt = Start.AddDays(1), ResumedAt = Start.AddDays(5) });

        await CheckAsync(5, ("kettle", 19));
        await CheckAsync(6, ("kettle", 19));

        Assert.Equal(2, (await AlertsAsync(watch)).Count);
    }

    private Task CheckAsync(int day, PriceResult answer) => RunAsync(day, _ => answer, "kettle");

    /// <summary>Checks only these listings. No price means the check failed.</summary>
    private Task CheckAsync(int day, params (string Listing, decimal? Price)[] answers) => RunAsync(
        day,
        listing => answers.Single(a => a.Listing == listing).Price is { } price
            ? new PriceResult.Found(price, "GBP", Condition.New, Delivery: 0) : new PriceResult.Failed("Closed"),
        [.. answers.Select(a => a.Listing)]);

    private async Task RunAsync(int day, Func<string, PriceResult> answer, params string[] due)
    {
        var now = Start.AddDays(day);
        await using (var connected = await database.ConnectAsync(Stop))
        {
            // A check on the same day comes a little later.
            while (await connected.PricePoints.AnyAsync(p => p.CheckedAt == now, Stop)) now = now.AddHours(1);
            await connected.Listings.ExecuteUpdateAsync(set => set.SetProperty(l => l.NextCheckAt, (DateTimeOffset?)null), Stop);
            await connected.Listings.Where(l => due.Contains(l.ExternalId)).ExecuteUpdateAsync(set => set.SetProperty(l => l.NextCheckAt, now), Stop);
        }
        var clock = new StoppedClock(now);
        var source = new FakePriceSource("test", (listing, _) => Task.FromResult(answer(listing.ExternalId)));
        await new PriceCheckJob(new PriceSources([source], database, clock, NullLogger<PriceSources>.Instance), database, clock, NullLogger<PriceCheckJob>.Instance)
            .RunAsync(Stop);
    }

    private Task<ProductWatch> WatchAsync(params string[] listings) => WatchAsync(watch => { }, packSize: 1, listings);

    private async Task<ProductWatch> WatchAsync(Action<ProductWatch> change, int packSize, params string[] listings)
    {
        var owner = new User { LoginId = $"{Guid.NewGuid()}" };
        var watch = new ProductWatch { OwnerId = owner.Id, Name = "Kettle", TargetPrice = 20, CreatedAt = Start.AddDays(-1), ExpiresAt = Start.AddDays(90) };
        change(watch);
        await using var connected = await database.ConnectAsync(Stop);
        connected.AddRange(owner, watch);
        foreach (var id in listings)
        {
            var listing = await connected.Listings.SingleOrDefaultAsync(l => l.ExternalId == id, Stop);
            if (listing is null) connected.Add(listing = new Listing { ShopId = _shop.Id, Source = "test", ExternalId = id });
            connected.Add(new WatchListing { OwnerId = owner.Id, WatchId = watch.Id, ListingId = listing.Id, PackSize = packSize });
        }
        await connected.SaveChangesAsync(Stop);
        return watch;
    }

    private async Task<List<Alert>> AlertsAsync(ProductWatch watch)
    {
        await using var connected = await database.ConnectAsync(Stop);
        return await connected.Alerts.Where(a => a.OwnerId == watch.OwnerId && a.WatchId == watch.Id).OrderBy(a => a.CreatedAt).ToListAsync(Stop);
    }

    private async Task SaveAsync(params object[] rows)
    {
        await using var connected = await database.ConnectAsync(Stop);
        connected.AddRange(rows);
        await connected.SaveChangesAsync(Stop);
    }

    private sealed class StoppedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
