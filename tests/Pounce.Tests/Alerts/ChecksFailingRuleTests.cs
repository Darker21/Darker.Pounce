using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Pounce.Core.Alerts;
using Pounce.Core.Checks;
using Pounce.Core.Data;
using Pounce.Core.Sources;
using Pounce.Tests.Data;
using Pounce.Tests.Sources;

namespace Pounce.Tests.Alerts;

public sealed class PostgresChecksFailingRuleTests(PostgresTestDatabase database)
    : ChecksFailingRuleTests(database), IClassFixture<PostgresTestDatabase>;

public sealed class DsqlChecksFailingRuleTests(DsqlTestDatabase database)
    : ChecksFailingRuleTests(database), IClassFixture<DsqlTestDatabase>;

/// <summary>Runs whole rounds of checks, because an alert is only useful if a round saves it.</summary>
public abstract class ChecksFailingRuleTests(TestDatabase database) : IAsyncLifetime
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
    [InlineData("three days of errors", "failed failed failed failed failed", "3")]
    [InlineData("only once until it works again", "failed failed failed failed failed failed failed failed failed failed failed failed", "3")]
    [InlineData("a price starts it again", "failed failed failed found failed failed", "")]
    [InlineData("so does not being there", "failed failed failed gone failed failed", "")]
    [InlineData("rate limits don't count", "limited limited limited limited limited", "")]
    [InlineData("rate limits don't reset it", "failed limited limited failed", "3")]
    [InlineData("again after it worked, but not within a week", "failed failed failed failed found failed failed failed failed failed failed", "3 10")]
    public async Task Owners_hear_once_each_time_a_listing_fails_for_three_days(string when, string answers, string expected)
    {
        var watch = await WatchAsync("kettle");

        var day = 0;
        foreach (var answer in answers.Split(' ')) await CheckAsync(day++, ("kettle", answer));

        var alerts = await OwnerAlertsAsync();
        Assert.True(expected == string.Join(" ", alerts.Select(a => (a.CreatedAt - Start).Days)), when);
        // Naming the product would show what someone else watches.
        Assert.All(alerts, alert => Assert.Equal((AlertType.ChecksFailing, "test", null, null), (alert.Type, alert.Source, alert.WatchId, alert.ListingId)));
        Assert.Empty(await AlertsAsync(watch));
    }

    [Fact]
    public async Task Several_failing_listings_at_one_source_are_one_alert_a_week()
    {
        await WatchAsync("kettle", "lamp");
        for (var day = 0; day <= 1; day++) await CheckAsync(day, ("kettle", "failed"), ("lamp", "found"));
        for (var day = 2; day <= 9; day++) await CheckAsync(day, ("kettle", "failed"), ("lamp", "failed"));
        Assert.Equal(3, (Assert.Single(await OwnerAlertsAsync()).CreatedAt - Start).Days);

        await CheckAsync(10, ("kettle", "failed"), ("lamp", "failed"));

        Assert.Equal([3, 10], (await OwnerAlertsAsync()).Select(a => (a.CreatedAt - Start).Days));
    }

    [Fact]
    public async Task Only_people_affected_for_three_days_since_they_started_or_renewed_count()
    {
        await WatchAsync(watch => watch.StoppedAt = Start, "kettle");
        await WatchAsync(watch => watch.ExpiresAt = Start.AddHours(1), "kettle");
        var renewed = await WatchAsync("kettle");
        await SaveAsync(new WatchPause { OwnerId = renewed.OwnerId, WatchId = renewed.Id, PausedAt = Start.AddDays(-1), ResumedAt = Start.AddDays(2) });

        for (var day = 0; day <= 4; day++) await CheckAsync(day, ("kettle", "failed"));
        Assert.Empty(await OwnerAlertsAsync());
        await CheckAsync(5, ("kettle", "failed"));

        Assert.Single(await OwnerAlertsAsync());
        await using var connected = await database.ConnectAsync(Stop);
        var affected = Assert.Single(await ChecksFailingRule.AffectedAsync(connected, "test", Start.AddDays(5), Stop));
        Assert.Equal((renewed.OwnerId, renewed.Id, Start.AddDays(2), false), (affected.OwnerId, affected.WatchId, affected.From, affected.Told));
    }

    [Fact]
    public async Task Source_is_working_while_another_listing_has_a_recent_answer()
    {
        await WatchAsync("kettle", "lamp");
        await CheckAsync(0, ("kettle", "failed"), ("lamp", "found"));
        Assert.True(await WorkingAsync(1));
        Assert.False(await WorkingAsync(2));

        await CheckAsync(2, ("kettle", "failed"), ("lamp", "gone"));
        Assert.True(await WorkingAsync(2));
        await CheckAsync(3, ("kettle", "failed"), ("lamp", "failed"));
        Assert.False(await WorkingAsync(3));

        async Task<bool> WorkingAsync(int day)
        {
            await using var connected = await database.ConnectAsync(Stop);
            return await ChecksFailingRule.IsSourceWorkingAsync(connected, "test", Start.AddDays(day), Stop);
        }
    }

    /// <summary>Checks only these listings, in this order: "found", "gone", "limited" or "failed".</summary>
    private async Task CheckAsync(int day, params (string Listing, string Answer)[] answers)
    {
        var now = Start.AddDays(day);
        string[] due = [.. answers.Select(a => a.Listing)];
        await using (var connected = await database.ConnectAsync(Stop))
        {
            await connected.Listings.ExecuteUpdateAsync(set => set.SetProperty(l => l.NextCheckAt, (DateTimeOffset?)null), Stop);
            for (var i = 0; i < due.Length; i++)
            {
                var at = now.AddSeconds(i - due.Length);
                await connected.Listings.Where(l => l.ExternalId == due[i]).ExecuteUpdateAsync(set => set.SetProperty(l => l.NextCheckAt, at), Stop);
            }
        }
        var clock = new StoppedClock(now);
        var source = new FakePriceSource("test", (listing, _) => Task.FromResult<PriceResult>(answers.Single(a => a.Listing == listing.ExternalId).Answer switch
        {
            "found" => new PriceResult.Found(30, "GBP", Condition.New, Delivery: 0),
            "gone" => new PriceResult.NotFound(),
            "limited" => new PriceResult.RateLimited(),
            _ => new PriceResult.Failed("Closed"),
        }));
        await new PriceCheckJob(new PriceSources([source], database, clock, NullLogger<PriceSources>.Instance), database, clock, NullLogger<PriceCheckJob>.Instance)
            .RunAsync(Stop);
    }

    private Task<ProductWatch> WatchAsync(params string[] listings) => WatchAsync(watch => { }, listings);

    private async Task<ProductWatch> WatchAsync(Action<ProductWatch> change, params string[] listings)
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
            connected.Add(new WatchListing { OwnerId = owner.Id, WatchId = watch.Id, ListingId = listing.Id, PackSize = 1 });
        }
        await connected.SaveChangesAsync(Stop);
        return watch;
    }

    private async Task<List<Alert>> AlertsAsync(ProductWatch watch)
    {
        await using var connected = await database.ConnectAsync(Stop);
        return await connected.Alerts.Where(a => a.OwnerId == watch.OwnerId && a.WatchId == watch.Id).OrderBy(a => a.CreatedAt).ToListAsync(Stop);
    }

    private async Task<List<Alert>> OwnerAlertsAsync()
    {
        await using var connected = await database.ConnectAsync(Stop);
        return await connected.Alerts.Where(a => a.OwnerId == null).OrderBy(a => a.CreatedAt).ToListAsync(Stop);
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
