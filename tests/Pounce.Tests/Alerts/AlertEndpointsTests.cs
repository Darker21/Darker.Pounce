using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pounce.Api.Alerts;
using Pounce.Core.Data;
using Pounce.Tests.Data;

namespace Pounce.Tests.Alerts;

public sealed class PostgresAlertEndpointsTests(ApiFactory factory, PostgresTestDatabase database)
    : AlertEndpointsTests(factory, database), IClassFixture<ApiFactory>, IClassFixture<PostgresTestDatabase>;

public sealed class DsqlAlertEndpointsTests(ApiFactory factory, DsqlTestDatabase database)
    : AlertEndpointsTests(factory, database), IClassFixture<ApiFactory>, IClassFixture<DsqlTestDatabase>;

public abstract class AlertEndpointsTests(ApiFactory factory, TestDatabase database) : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2030, 1, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly Shop _shop = new() { Name = "Amazon", Source = "test", ExternalId = "a" };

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

    [Fact]
    public async Task Someone_new_has_no_alerts()
    {
        var list = await ListAsync();

        Assert.Equal(0, list.Unread);
        Assert.Empty(list.Latest);
    }

    [Fact]
    public async Task Latest_ten_are_listed_newest_first_and_every_unread_one_is_counted()
    {
        var kettle = await WatchAsync("Kettle");
        for (var day = 0; day < 12; day++) await AlertAsync(kettle, day, price: 100 - day);

        var list = await ListAsync();

        Assert.Equal(12, list.Unread);
        Assert.Equal(Enumerable.Range(2, 10).Reverse().Select(day => (decimal?)(100m - day)), list.Latest.Select(alert => alert.Price));
        var newest = list.Latest[0];
        Assert.Equal((kettle.Id, "Kettle", "Amazon", true, Start.AddDays(11), false),
            (newest.WatchId, newest.Product, newest.Shop, newest.IncludesDelivery, newest.CreatedAt, newest.Read));
    }

    [Fact]
    public async Task Opening_one_marks_only_that_one_as_read_and_keeps_when()
    {
        var kettle = await WatchAsync("Kettle");
        var first = await AlertAsync(kettle, 0);
        var second = await AlertAsync(kettle, 1);

        Assert.Equal(HttpStatusCode.NoContent, await ReadAsync(first.Id));
        var when = await ReadAtAsync(first.Id);
        Assert.Equal(HttpStatusCode.NoContent, await ReadAsync(first.Id));

        var list = await ListAsync();
        Assert.Equal(1, list.Unread);
        Assert.Equal([(second.Id, false), (first.Id, true)], list.Latest.Select(alert => (alert.Id, alert.Read)));
        Assert.NotNull(when);
        Assert.Equal(when, await ReadAtAsync(first.Id));
    }

    [Fact]
    public async Task Marking_all_as_read_leaves_one_that_arrived_since()
    {
        var kettle = await WatchAsync("Kettle");
        await AlertAsync(kettle, 0);
        await AlertAsync(kettle, 1);
        var seen = (await ListAsync()).Latest[0].CreatedAt;
        var late = await AlertAsync(kettle, 2);

        Assert.Equal(HttpStatusCode.NoContent, await ReadAllAsync(seen));

        var list = await ListAsync();
        Assert.Equal(1, list.Unread);
        Assert.Equal(late.Id, Assert.Single(list.Latest, alert => !alert.Read).Id);
    }

    [Fact]
    public async Task People_only_see_and_change_their_own()
    {
        var theirs = await AlertAsync(await WatchAsync("Theirs", "person-2"), 0);
        var mine = await AlertAsync(await WatchAsync("Mine"), 0);

        Assert.Equal(mine.Id, Assert.Single((await ListAsync()).Latest).Id);
        Assert.Equal(HttpStatusCode.NotFound, await ReadAsync(theirs.Id));
        Assert.Equal(HttpStatusCode.NotFound, await ReadAsync(Guid.NewGuid()));
        await ReadAllAsync(Start.AddDays(1));

        Assert.Equal(0, (await ListAsync()).Unread);
        Assert.Equal(1, (await ListAsync("person-2")).Unread);
    }

    [Fact]
    public async Task Alerts_for_a_stopped_product_are_hidden_until_it_is_put_back()
    {
        var kettle = await WatchAsync("Kettle");
        await AlertAsync(kettle, 0);

        await StopAsync(Start);
        var stopped = await ListAsync();
        Assert.Equal(0, stopped.Unread);
        Assert.Empty(stopped.Latest);

        await StopAsync(null);
        Assert.Equal(1, (await ListAsync()).Unread);

        async Task StopAsync(DateTimeOffset? when)
        {
            await using var connected = await database.ConnectAsync(Stop);
            await connected.ProductWatches.ExecuteUpdateAsync(set => set.SetProperty(w => w.StoppedAt, when), Stop);
        }
    }

    [Fact]
    public async Task Only_owners_see_and_read_the_alerts_for_every_owner()
    {
        var broken = new Alert { OwnerId = null, Type = AlertType.SourceBroken, Source = "test", CreatedAt = Start };
        await SaveAsync(broken);

        Assert.Empty((await ListAsync(group: "Admin")).Latest);
        Assert.Equal(HttpStatusCode.NotFound, (await Client(group: "Admin").PostAsync($"/api/alerts/{broken.Id}/read", null, Stop)).StatusCode);

        var owner = await ListAsync(group: "Owner");
        var shown = Assert.Single(owner.Latest);
        Assert.Equal((AlertType.SourceBroken, null, null, "Amazon", null), (shown.Type, shown.WatchId, shown.Product, shown.Shop, shown.Price));
        Assert.Equal(HttpStatusCode.NoContent, (await Client(group: "Owner").PostAsync($"/api/alerts/{broken.Id}/read", null, Stop)).StatusCode);
        Assert.Equal(0, (await ListAsync(group: "Owner")).Unread);
    }

    [Fact]
    public async Task Gone_listing_counts_the_other_shops_still_checked_daily()
    {
        var kettle = await WatchAsync("Kettle");
        var now = DateTimeOffset.UtcNow;
        Listing gone = Shop(now.AddDays(-10)), found = Shop(null), lately = Shop(now.AddDays(-1)), weekly = Shop(now.AddDays(-5));
        var elsewhere = new Shop { Name = "Closed", Source = "test", ExternalId = "closed", Enabled = false };
        var closed = new Listing { ShopId = elsewhere.Id, Source = "test", ExternalId = "closed" };
        var alert = new Alert { OwnerId = kettle.OwnerId, Type = AlertType.ListingGone, WatchId = kettle.Id, ListingId = gone.Id, CreatedAt = Start };
        await SaveAsync([elsewhere, gone, found, lately, weekly, closed, alert,
            .. new[] { gone, found, lately, weekly, closed }.Select(l => new WatchListing { OwnerId = kettle.OwnerId, WatchId = kettle.Id, ListingId = l.Id, PackSize = 1 })]);

        var shown = Assert.Single((await ListAsync()).Latest);

        Assert.Equal((AlertType.ListingGone, kettle.Id, "Kettle", "Amazon", null, 2), (shown.Type, shown.WatchId, shown.Product, shown.Shop, shown.Price, shown.OtherShops));

        Listing Shop(DateTimeOffset? notFoundSince) => new() { ShopId = _shop.Id, Source = "test", ExternalId = $"{Guid.NewGuid()}", NotFoundSince = notFoundSince };
    }

    [Fact]
    public async Task Owner_can_tell_the_people_affected_once_without_learning_who_they_are()
    {
        var kettle = await WatchAsync("Kettle", "person-2");
        var lamp = await WatchAsync("Lamp", "person-3");
        var alert = await FailingAsync(working: true, kettle, lamp);
        Assert.Equal(Forwarding.Ready, await ForwardingAsync());

        Assert.Equal(HttpStatusCode.NoContent, await ForwardAsync(alert.Id));
        Assert.Equal(HttpStatusCode.NoContent, await ForwardAsync(alert.Id));

        foreach (var (person, product) in new[] { ("person-2", "Kettle"), ("person-3", "Lamp") })
        {
            var told = Assert.Single((await ListAsync(person)).Latest);
            Assert.Equal((AlertType.ProductFailing, product, "Amazon", false), (told.Type, told.Product, told.Shop, told.Read));
        }
        var owner = await ListAsync(group: "Owner");
        var shown = Assert.Single(owner.Latest);
        Assert.Equal((0, Forwarding.Done, null, null), (owner.Unread, shown.Forwarding, shown.Product, shown.WatchId));

        // A later alert about the same failure finds nobody left to tell.
        var later = new Alert { OwnerId = null, Type = AlertType.ChecksFailing, Source = "test", CreatedAt = DateTimeOffset.UtcNow.AddDays(1) };
        await SaveAsync(later);
        Assert.Equal(Forwarding.NobodyToTell, await ForwardingAsync());
        Assert.Equal(HttpStatusCode.Conflict, await ForwardAsync(later.Id));
        Assert.Single((await ListAsync("person-2")).Latest);
    }

    [Fact]
    public async Task Nobody_is_told_while_the_source_itself_looks_broken()
    {
        var alert = await FailingAsync(working: false, await WatchAsync("Kettle", "person-2"));

        Assert.Equal(Forwarding.SourceFailing, await ForwardingAsync());
        Assert.Equal(HttpStatusCode.Conflict, await ForwardAsync(alert.Id));
        Assert.Empty((await ListAsync("person-2")).Latest);
    }

    [Fact]
    public async Task Only_an_owner_can_pass_on_and_only_an_alert_about_failing_checks()
    {
        var kettle = await WatchAsync("Kettle", "person-2");
        var alert = await FailingAsync(working: true, kettle);
        var broken = new Alert { OwnerId = null, Type = AlertType.SourceBroken, Source = "test", CreatedAt = Start };
        await SaveAsync(broken);

        foreach (var group in new[] { "Member", "Admin" }) Assert.Equal(HttpStatusCode.NotFound, await ForwardAsync(alert.Id, group));
        Assert.Equal(HttpStatusCode.Forbidden, await ForwardAsync(alert.Id, "nobody"));
        Assert.Equal(HttpStatusCode.NotFound, await ForwardAsync(broken.Id));
        Assert.Empty((await ListAsync("person-2")).Latest);
    }

    /// <summary>One listing that has failed for five days for each watch, and the alert Owners got about it.</summary>
    private async Task<Alert> FailingAsync(bool working, params ProductWatch[] watches)
    {
        var now = DateTimeOffset.UtcNow;
        await using (var connected = await database.ConnectAsync(Stop))
            await connected.ProductWatches.ExecuteUpdateAsync(set => set.SetProperty(w => w.CreatedAt, now.AddDays(-10)), Stop);
        foreach (var watch in watches)
        {
            var listing = new Listing { ShopId = _shop.Id, Source = "test", ExternalId = $"{Guid.NewGuid()}", FailingSince = now.AddDays(-5) };
            await SaveAsync(listing, new WatchListing { OwnerId = watch.OwnerId, WatchId = watch.Id, ListingId = listing.Id, PackSize = 1 });
        }
        await SaveAsync(new Listing { ShopId = _shop.Id, Source = "test", ExternalId = "other", LastCheckedAt = now.AddDays(working ? -1 : -4) });
        var alert = new Alert { OwnerId = null, Type = AlertType.ChecksFailing, Source = "test", CreatedAt = now };
        await SaveAsync(alert);
        return alert;
    }

    private async Task<Forwarding?> ForwardingAsync() => (await ListAsync(group: "Owner")).Latest[0].Forwarding;

    private async Task<HttpStatusCode> ForwardAsync(Guid id, string group = "Owner") =>
        (await Client(group: group).PostAsync($"/api/alerts/{id}/forward", null, Stop)).StatusCode;

    [Fact]
    public async Task Person_without_a_role_is_refused()
    {
        var alert = await AlertAsync(await WatchAsync("Kettle"), 0);
        var client = Client("person-1", "nobody");

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/alerts", Stop)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/alerts/{alert.Id}/read", null, Stop)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/alerts/read-all", new ReadAllAlertsRequest(Start), Stop)).StatusCode);
    }

    private async Task<ProductWatch> WatchAsync(string name, string person = "person-1")
    {
        var owner = new User { LoginId = person };
        var watch = new ProductWatch { OwnerId = owner.Id, Name = name, TargetPrice = 100, CreatedAt = Start, ExpiresAt = Start.AddDays(90) };
        await SaveAsync(owner, watch);
        return watch;
    }

    private async Task<Alert> AlertAsync(ProductWatch watch, int day, decimal price = 90)
    {
        var listing = new Listing { ShopId = _shop.Id, Source = "test", ExternalId = $"{Guid.NewGuid()}" };
        var alert = new Alert
        {
            OwnerId = watch.OwnerId,
            Type = AlertType.TargetPrice,
            WatchId = watch.Id,
            ListingId = listing.Id,
            Price = price,
            IncludesDelivery = true,
            CreatedAt = Start.AddDays(day),
        };
        await SaveAsync(listing, alert);
        return alert;
    }

    private async Task SaveAsync(params object[] rows)
    {
        await using var connected = await database.ConnectAsync(Stop);
        connected.AddRange(rows);
        await connected.SaveChangesAsync(Stop);
    }

    private async Task<DateTimeOffset?> ReadAtAsync(Guid id)
    {
        await using var connected = await database.ConnectAsync(Stop);
        return (await connected.Alerts.SingleAsync(alert => alert.Id == id, Stop)).ReadAt;
    }

    private async Task<AlertList> ListAsync(string person = "person-1", string group = "Member") =>
        (await Client(person, group).GetFromJsonAsync<AlertList>("/api/alerts", Stop))!;

    private async Task<HttpStatusCode> ReadAsync(Guid id) => (await Client().PostAsync($"/api/alerts/{id}/read", null, Stop)).StatusCode;

    private async Task<HttpStatusCode> ReadAllAsync(DateTimeOffset upTo) =>
        (await Client().PostAsJsonAsync("/api/alerts/read-all", new ReadAllAlertsRequest(upTo), Stop)).StatusCode;

    private HttpClient Client(string person = "person-1", string group = "Member")
    {
        var client = factory.WithWebHostBuilder(host => host.ConfigureTestServices(services => services.AddSingleton<IPounceDatabase>(database))).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.Token([group], person: person));
        return client;
    }
}
