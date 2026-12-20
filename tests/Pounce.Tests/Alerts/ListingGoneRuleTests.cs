using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Pounce.Core.Checks;
using Pounce.Core.Data;
using Pounce.Core.Sources;
using Pounce.Tests.Data;
using Pounce.Tests.Sources;

namespace Pounce.Tests.Alerts;

public sealed class PostgresListingGoneRuleTests(PostgresTestDatabase database)
    : ListingGoneRuleTests(database), IClassFixture<PostgresTestDatabase>;

public sealed class DsqlListingGoneRuleTests(DsqlTestDatabase database)
    : ListingGoneRuleTests(database), IClassFixture<DsqlTestDatabase>;

/// <summary>Runs whole rounds of checks, because an alert is only useful if a round saves it.</summary>
public abstract class ListingGoneRuleTests(TestDatabase database) : IAsyncLifetime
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
    [InlineData("gone for three days", "gone gone gone gone", "3")]
    [InlineData("still gone a week later", "gone gone gone gone - - - - - - gone", "3")]
    [InlineData("failures don't count", "failed failed failed gone gone gone failed gone", "7")]
    [InlineData("back before three days", "gone gone found gone gone gone", "")]
    [InlineData("back, then gone again", "gone gone gone gone found gone gone gone gone", "3 8")]
    public async Task Alerts_once_each_time_it_has_been_gone_for_three_days(string when, string answers, string expected)
    {
        var watch = await WatchAsync("kettle");

        var day = 0;
        foreach (var answer in answers.Split(' ')) await CheckAsync(day++, ("kettle", answer));

        var alerts = await AlertsAsync(watch);
        Assert.True(expected == string.Join(" ", alerts.Select(a => (a.CreatedAt - Start).Days)), when);
        Assert.All(alerts, alert => Assert.Equal((AlertType.ListingGone, null), (alert.Type, alert.Price)));
    }

    [Fact]
    public async Task Each_person_counts_from_when_they_started_or_renewed()
    {
        var first = await WatchAsync("kettle");
        var later = await WatchAsync("kettle");
        var renewed = await WatchAsync("kettle");
        await SaveAsync(new WatchPause { OwnerId = renewed.OwnerId, WatchId = renewed.Id, PausedAt = Start.AddDays(-1), ResumedAt = Start.AddDays(1) });
        var stopped = await WatchAsync(watch => watch.StoppedAt = Start, "kettle");
        var expired = await WatchAsync(watch => watch.ExpiresAt = Start, "kettle");
        await using (var setUp = await database.ConnectAsync(Stop))
            await setUp.ProductWatches.Where(w => w.Id == later.Id).ExecuteUpdateAsync(set => set.SetProperty(w => w.CreatedAt, Start.AddDays(2)), Stop);

        for (var day = 0; day <= 5; day++) await CheckAsync(day, ("kettle", "gone"));

        Assert.Equal(3, (Assert.Single(await AlertsAsync(first)).CreatedAt - Start).Days);
        Assert.Equal(4, (Assert.Single(await AlertsAsync(renewed)).CreatedAt - Start).Days);
        Assert.Equal(5, (Assert.Single(await AlertsAsync(later)).CreatedAt - Start).Days);
        Assert.Empty(await AlertsAsync(stopped));
        Assert.Empty(await AlertsAsync(expired));
        await using var connected = await database.ConnectAsync(Stop);
        Assert.All(await connected.Alerts.ToListAsync(Stop), alert => Assert.NotNull(alert.OwnerId));
    }

    [Theory]
    [InlineData("found gone gone", true)]
    [InlineData("found found gone", false)]
    [InlineData("found found gone gone", false)]
    [InlineData("found gone gone gone", true)]
    [InlineData("gone gone", false)]
    public async Task Source_looks_broken_when_more_than_half_of_at_least_three_are_gone(string answers, bool broken)
    {
        var listings = answers.Split(' ').Select((answer, i) => ($"listing {i}", answer)).ToArray();
        await WatchAsync([.. listings.Select(l => l.Item1)]);

        await CheckAsync(0, listings);

        Assert.Equal(broken ? 1 : 0, (await OwnerAlertsAsync()).Count);
    }

    [Fact]
    public async Task Broken_source_tells_only_owners_and_at_most_weekly_then_people_once_it_is_fixed()
    {
        var watch = await WatchAsync("found", "gone", "lost");

        for (var day = 0; day <= 3; day++) await CheckAsync(day, ("found", "found"), ("gone", "gone"), ("lost", "gone"));
        var broken = Assert.Single(await OwnerAlertsAsync());
        Assert.Equal((AlertType.SourceBroken, "test", null, null, Start), (broken.Type, broken.Source, broken.WatchId, broken.ListingId, broken.CreatedAt));
        Assert.Empty(await AlertsAsync(watch));

        await CheckAsync(7, ("found", "found"), ("gone", "gone"), ("lost", "gone"));
        Assert.Equal(2, (await OwnerAlertsAsync()).Count);

        await CheckAsync(8, ("lost", "found"), ("found", "found"));
        await CheckAsync(9, ("gone", "gone"));
        Assert.Equal("gone", await ExternalIdAsync(Assert.Single(await AlertsAsync(watch)).ListingId));
    }

    /// <summary>Checks only these listings, in this order: "found", "gone" or "failed". A dash checks nothing that day.</summary>
    private async Task CheckAsync(int day, params (string Listing, string Answer)[] answers)
    {
        answers = [.. answers.Where(a => a.Answer != "-")];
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

    private async Task<string> ExternalIdAsync(Guid? listing)
    {
        await using var connected = await database.ConnectAsync(Stop);
        return await connected.Listings.Where(l => l.Id == listing).Select(l => l.ExternalId).SingleAsync(Stop);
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
