using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Pounce.Core.Data;
using Pounce.Core.Sources;

namespace Pounce.Tests.Data;

public sealed class PostgresWatchCleanupTests(PostgresTestDatabase database) : WatchCleanupTests(database), IClassFixture<PostgresTestDatabase>;

public sealed class DsqlWatchCleanupTests(DsqlTestDatabase database) : WatchCleanupTests(database), IClassFixture<DsqlTestDatabase>;

public abstract class WatchCleanupTests(TestDatabase database) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2030, 6, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly Shop _shop = new() { Name = "Shop", Source = "test", ExternalId = "shop" };
    private Listing _listing = null!;

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.EmptyAsync();
        _listing = new() { ShopId = _shop.Id, Source = "test", ExternalId = "1" };
        await SaveAsync(_shop);
        await SaveAsync(_listing);
        await SaveAsync(new PricePoint { ListingId = _listing.Id, CheckedAt = Now.AddDays(-60), Price = 5, Currency = "GBP", Condition = Condition.New });
    }

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Only_watches_stopped_over_30_days_ago_are_deleted()
    {
        await WatchAsync("old", Now.AddDays(-30).AddMinutes(-1));
        await WatchAsync("recent", Now.AddDays(-30).AddMinutes(1));
        // It expired long ago, but it can still be renewed.
        await WatchAsync("expired", null);

        await RunAsync();
        await RunAsync();

        await using var connected = await database.ConnectAsync(Stop);
        Assert.Equal(["expired", "recent"], await connected.ProductWatches.Select(w => w.Name).Order().ToListAsync(Stop));
    }

    [Fact]
    public async Task Everything_of_the_watch_goes_and_everyone_elses_stays()
    {
        await WatchAsync("old", Now.AddDays(-31));
        var kept = await WatchAsync("kept", null);

        await RunAsync();

        await using var connected = await database.ConnectAsync(Stop);
        Assert.Equal(kept.Id, (await connected.WatchListings.SingleAsync(Stop)).WatchId);
        Assert.Equal(kept.Id, (await connected.WatchPauses.SingleAsync(Stop)).WatchId);
        Assert.Equal(kept.Id, (await connected.WatchDestinations.SingleAsync(Stop)).WatchId);
        // The others are Owners' alerts, which aren't about a watch.
        var alerts = await connected.Alerts.ToListAsync(Stop);
        Assert.Equal([null, null, kept.Id], alerts.Select(a => a.WatchId).Order());
        Assert.Equal(alerts.Single(a => a.WatchId == kept.Id).Id, (await connected.NotificationDeliveries.SingleAsync(Stop)).AlertId);
        // People, listings and prices are kept.
        Assert.Equal((2, 1, 1), (await connected.Users.CountAsync(Stop), await connected.Listings.CountAsync(Stop), await connected.PricePoints.CountAsync(Stop)));
    }

    [Fact]
    public async Task Browsers_are_deleted_once_removing_them_can_no_longer_be_undone()
    {
        await BrowserAsync("old", Now.AddSeconds(-61));
        await BrowserAsync("recent", Now.AddSeconds(-59));
        await BrowserAsync("added", null);

        await RunAsync();

        await using var connected = await database.ConnectAsync(Stop);
        Assert.Equal(["added", "recent"], await connected.NotificationBrowsers.Select(b => b.Name).Order().ToListAsync(Stop));

        Task BrowserAsync(string name, DateTimeOffset? removedAt) => SaveAsync(
            new NotificationBrowser { OwnerId = Guid.NewGuid(), Name = name, Settings = "locked", CreatedAt = Now.AddDays(-1), RemovedAt = removedAt });
    }

    private async Task RunAsync() => await new WatchCleanup(database, new StoppedClock(), NullLogger<WatchCleanup>.Instance).RunAsync(Stop);

    /// <summary>A watch belonging to someone new, with one of everything a watch can have.</summary>
    private async Task<ProductWatch> WatchAsync(string name, DateTimeOffset? stoppedAt)
    {
        var owner = new User { LoginId = name };
        await SaveAsync(owner);
        var watch = new ProductWatch
        {
            OwnerId = owner.Id,
            Name = name,
            TargetPrice = 1,
            CreatedAt = Now.AddDays(-150),
            ExpiresAt = Now.AddDays(-60),
            StoppedAt = stoppedAt,
        };
        await SaveAsync(watch);
        var alert = new Alert { OwnerId = owner.Id, Type = AlertType.TargetPrice, WatchId = watch.Id, ListingId = _listing.Id, CreatedAt = Now.AddDays(-60) };
        await SaveAsync(
            new WatchListing { OwnerId = owner.Id, WatchId = watch.Id, ListingId = _listing.Id },
            new WatchPause { OwnerId = owner.Id, WatchId = watch.Id, PausedAt = Now.AddDays(-90), ResumedAt = Now.AddDays(-80) },
            new WatchDestination { OwnerId = owner.Id, WatchId = watch.Id, DestinationId = Guid.NewGuid() },
            alert,
            new Alert { OwnerId = null, Type = AlertType.SourceBroken, Source = "test", CreatedAt = Now.AddDays(-60) },
            new NotificationDelivery { OwnerId = owner.Id, AlertId = alert.Id, DestinationId = Guid.NewGuid() });
        return watch;
    }

    private async Task SaveAsync(params object[] rows)
    {
        await using var connected = await database.ConnectAsync(Stop);
        connected.AddRange(rows);
        await connected.SaveChangesAsync(Stop);
    }

    private sealed class StoppedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
