using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pounce.Api.Products;
using Pounce.Core.Data;
using Pounce.Core.Prices;
using Pounce.Core.Sources;
using Pounce.Tests.Data;
using Pounce.Tests.Sources;

namespace Pounce.Tests.Products;

public sealed class PostgresListProductWatchesTests(ApiFactory factory, PostgresTestDatabase database)
    : ListProductWatchesTests(factory, database), IClassFixture<ApiFactory>, IClassFixture<PostgresTestDatabase>;

public sealed class DsqlListProductWatchesTests(ApiFactory factory, DsqlTestDatabase database)
    : ListProductWatchesTests(factory, database), IClassFixture<ApiFactory>, IClassFixture<DsqlTestDatabase>;

public abstract class ListProductWatchesTests(ApiFactory factory, TestDatabase database) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private readonly Shop _amazon = new() { Name = "Amazon", Source = "a", ExternalId = "a" };
    private readonly Shop _scan = new() { Name = "Scan", Source = "b", ExternalId = "b" };
    private readonly User _me = new() { LoginId = "person-1" };
    private readonly User _other = new() { LoginId = "person-2" };
    private readonly List<object> _rows = [];

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.EmptyAsync();
        _rows.AddRange([_amazon, _scan, _me, _other]);
    }

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Best_price_comes_from_the_cheapest_shop_including_delivery()
    {
        var watch = Watch(_me, "Kettle", target: 20);
        Price(Link(watch, _amazon), hoursAgo: 1, 25, delivery: 5);
        Price(Link(watch, _scan), hoursAgo: 2, 28, delivery: 0);

        var kettle = Assert.Single(await ListAsync());

        Assert.Equal(new WatchSummary(watch.Id, "Kettle", "Scan", 20, new ItemPrice(28, "GBP", true), null, WatchStatus.Waiting), kettle);
    }

    [Theory]
    [InlineData(20.01, WatchStatus.Waiting)]
    [InlineData(20, WatchStatus.BelowTarget)]
    public async Task Target_is_reached_at_the_exact_price(double price, WatchStatus expected)
    {
        Price(Link(Watch(_me, "Kettle", target: 20), _amazon), hoursAgo: 1, (decimal)price, delivery: null);

        var kettle = Assert.Single(await ListAsync());

        Assert.Equal((expected, false), (kettle.Status, kettle.BestPrice!.IncludesDelivery));
    }

    [Fact]
    public async Task Pack_price_is_for_one_item()
    {
        Price(Link(Watch(_me, "Cans", target: 3), _amazon, packSize: 3), hoursAgo: 1, 8.91m, delivery: 0);

        Assert.Equal((2.97m, WatchStatus.BelowTarget), Assert.Single(await ListAsync()) is var cans ? (cans.BestPrice!.Amount, cans.Status) : default);
    }

    [Fact]
    public async Task Change_compares_the_best_price_with_the_check_before()
    {
        var watch = Watch(_me, "Kettle");
        var (amazon, scan) = (Link(watch, _amazon), Link(watch, _scan));
        Price(amazon, hoursAgo: 49, 1, delivery: 0);
        Price(amazon, hoursAgo: 25, 30, delivery: 0);
        Price(amazon, hoursAgo: 1, 25, delivery: 0);
        Price(scan, hoursAgo: 25, 28, delivery: 0);
        Price(scan, hoursAgo: 1, 29, delivery: 0);

        Assert.Equal(-3, Assert.Single(await ListAsync()).Change);
    }

    [Fact]
    public async Task Change_is_unknown_when_the_two_prices_cannot_be_compared()
    {
        var newShop = Watch(_me, "A shop's first price");
        Price(Link(newShop, _amazon), hoursAgo: 1, 10, delivery: 0);
        var known = Link(newShop, _scan);
        Price(known, hoursAgo: 25, 30, delivery: 0);
        Price(known, hoursAgo: 1, 30, delivery: 0);
        var delivery = Link(Watch(_me, "Delivery became known"), _amazon);
        Price(delivery, hoursAgo: 25, 10, delivery: null);
        Price(delivery, hoursAgo: 1, 10, delivery: 5);

        Assert.All(await ListAsync(), watch => Assert.Null(watch.Change));
    }

    [Fact]
    public async Task Old_price_is_never_below_target_or_chosen_over_a_newer_one()
    {
        var mixed = Watch(_me, "Mixed", target: 20);
        Price(Link(mixed, _amazon), hoursAgo: 40, 10, delivery: 0);
        Price(Link(mixed, _scan), hoursAgo: 30, 25, delivery: 0);
        Price(Link(Watch(_me, "Old", target: 20), _amazon), hoursAgo: 40, 10, delivery: 0);

        var watches = await ListAsync();

        Assert.Equal([(25m, WatchStatus.Waiting), (10m, WatchStatus.ChecksDelayed)], watches.Select(w => (w.BestPrice!.Amount, w.Status)));
    }

    [Fact]
    public async Task Watch_without_a_price_waits_and_then_says_checks_are_delayed()
    {
        var recent = Watch(_me, "New", daysAgo: 1);
        Link(recent, _scan);
        Link(recent, _amazon);
        Link(Watch(_me, "Old", daysAgo: 2), _amazon);

        var watches = await ListAsync();

        Assert.Equal([("Amazon, Scan", WatchStatus.Waiting), ("Amazon", WatchStatus.ChecksDelayed)], watches.Select(w => (w.Shop, w.Status)));
        Assert.All(watches, watch => Assert.Null(watch.BestPrice));
    }

    [Fact]
    public async Task Product_is_only_gone_when_every_shop_has_lost_it_for_long_enough()
    {
        Link(Watch(_me, "1 gone"), _amazon, missingDays: 3);
        Link(Watch(_me, "2 only just missing"), _amazon, missingDays: 2);
        var half = Watch(_me, "3 half gone");
        Link(half, _amazon, missingDays: 3);
        Link(half, _scan);

        Assert.Equal([WatchStatus.NoLongerFound, WatchStatus.ChecksDelayed, WatchStatus.ChecksDelayed], (await ListAsync()).Select(w => w.Status));
    }

    [Fact]
    public async Task Nothing_shows_that_someone_else_watches_the_same_listing()
    {
        var theirs = Watch(_other, "Secret plans", target: 999);
        var (priced, gone) = (Link(theirs, _amazon), Link(theirs, _scan, missingDays: 5));
        Price(priced, hoursAgo: 30, 10, delivery: 0);
        Price(priced, hoursAgo: 25, 12, delivery: 0);
        Share(Watch(_me, "Gone", daysAgo: 1), gone);
        Share(Watch(_me, "Priced", daysAgo: 1), priced);

        var mine = await ListAsync();

        Assert.Equal(["Gone", "Priced"], mine.Select(watch => watch.Name));
        Assert.All(mine, watch => Assert.Equal((null, null, WatchStatus.Waiting), (watch.BestPrice, watch.Change, watch.Status)));
        Assert.Equal("Secret plans", Assert.Single(await ListAsync("person-2")).Name);
    }

    [Fact]
    public async Task Newcomer_has_an_empty_list_and_someone_without_a_role_has_none()
    {
        Link(Watch(_me, "Kettle"), _amazon);

        Assert.Empty(await ListAsync("person-3"));
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("person-1", "nobody").GetAsync("/api/product-watches", Stop)).StatusCode);
    }

    [Fact]
    public async Task One_watch_shows_its_best_price_each_day_and_every_shop()
    {
        var watch = Watch(_me, "Cans", target: 3);
        var (amazon, scan) = (Link(watch, _amazon, packSize: 2), Link(watch, _scan));
        var gone = Link(watch, _scan, missingDays: 3);
        Price(amazon, hoursAgo: 96, 10, delivery: null);
        Price(scan, hoursAgo: 96, 4, delivery: 0);
        // Only Amazon was checked the next day, so Scan's price from the day before still counts.
        Price(amazon, hoursAgo: 72, 10, delivery: 0);
        // Two days without Scan is too long.
        Price(amazon, hoursAgo: 48, 10, delivery: 0);
        Price(amazon, hoursAgo: 0, 6, delivery: 0);
        Link(Watch(_me, "Another"), _amazon);

        var cans = await ShowAsync(watch.Id);

        Assert.Equal(("Cans", 3m, WatchStatus.BelowTarget), (cans!.Summary.Name, cans.Summary.BestPrice!.Amount, cans.Summary.Status));
        Assert.Equal([new(Day(96), 4, true), new(Day(72), 4, true), new(Day(48), 5, true), new(Day(0), 3, true)], cans.History);
        Assert.Equal(
            [("Amazon", amazon.ExternalId, 3m, false), ("Scan", scan.ExternalId, 4m, false), ("Scan", gone.ExternalId, null, true)],
            cans.Shops.Select(shop => (shop.Shop, shop.Reference, shop.Price?.Amount, shop.NoLongerFound)));
    }

    [Fact]
    public async Task Each_shop_links_to_its_own_page_if_its_source_knows_it()
    {
        // The fake source's key is "search". Nothing is set up for the other shop.
        var known = Add(new Shop { Name = "Known", Source = "search", ExternalId = "uk" });
        var watch = Watch(_me, "Kettle");
        var listing = Link(watch, known);
        Link(watch, _scan);

        var kettle = await ShowAsync(watch.Id);

        Assert.Equal([("Known", $"https://shop.example/uk/{listing.ExternalId}"), ("Scan", null)], kettle!.Shops.Select(shop => (shop.Shop, shop.Address?.ToString())));
    }

    [Fact]
    public async Task One_watch_never_shows_prices_from_before_it_started()
    {
        var shared = Link(Watch(_other, "Secret plans"), _amazon);
        Price(shared, hoursAgo: 72, 10, delivery: 0);
        Price(shared, hoursAgo: 1, 12, delivery: 0);
        var gone = Link(Watch(_other, "Also secret"), _scan, missingDays: 5);
        var mine = Watch(_me, "Mine", daysAgo: 1);
        Share(mine, shared);
        Share(mine, gone);

        var shown = await ShowAsync(mine.Id);

        Assert.Equal(12, Assert.Single(shown!.History).Amount);
        Assert.Equal((null, null, false), shown.Shops[1] is var scan ? (scan.Price, scan.CheckedAt, scan.NoLongerFound) : default);
    }

    [Fact]
    public async Task Another_persons_watch_or_a_stopped_one_is_not_found()
    {
        var kettle = Watch(_me, "Kettle");
        Link(kettle, _amazon);
        var stopped = Watch(_me, "Stopped");
        stopped.StoppedAt = Now;
        Link(stopped, _scan);

        Assert.NotNull(await ShowAsync(kettle.Id));
        Assert.Null(await ShowAsync(kettle.Id, "person-2"));
        Assert.Null(await ShowAsync(Guid.NewGuid()));
        Assert.Null(await ShowAsync(stopped.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("person-1", "nobody").GetAsync($"/api/product-watches/{kettle.Id}", Stop)).StatusCode);
    }

    private static DateOnly Day(int hoursAgo) => DateOnly.FromDateTime(Now.AddHours(-hoursAgo).UtcDateTime);

    private async Task<WatchDetails?> ShowAsync(Guid id, string person = "person-1")
    {
        await SaveAsync();
        var response = await Client(person, "Member").GetAsync($"/api/product-watches/{id}", Stop);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        return await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<WatchDetails>(Stop);
    }

    private ProductWatch Watch(User owner, string name, decimal target = 20, int daysAgo = 30) =>
        Add(new ProductWatch { OwnerId = owner.Id, Name = name, TargetPrice = target, CreatedAt = Now.AddDays(-daysAgo), ExpiresAt = Now.AddDays(60) });

    private Listing Link(ProductWatch watch, Shop shop, int packSize = 1, int? missingDays = null)
    {
        var listing = Add(new Listing
        {
            ShopId = shop.Id,
            Source = shop.Source,
            ExternalId = $"{_rows.Count}",
            NotFoundSince = missingDays is { } days ? Now.AddDays(-days) : null,
        });
        Share(watch, listing, packSize);
        return listing;
    }

    private void Share(ProductWatch watch, Listing listing, int packSize = 1) =>
        Add(new WatchListing { OwnerId = watch.OwnerId, WatchId = watch.Id, ListingId = listing.Id, PackSize = packSize });

    private void Price(Listing listing, int hoursAgo, decimal price, decimal? delivery) => Add(new PricePoint
    {
        ListingId = listing.Id,
        CheckedAt = Now.AddHours(-hoursAgo),
        Price = price,
        Currency = "GBP",
        Delivery = delivery,
        Condition = Condition.New,
    });

    private T Add<T>(T row) where T : class
    {
        _rows.Add(row);
        return row;
    }

    private async Task SaveAsync()
    {
        await using var connected = await database.ConnectAsync(Stop);
        connected.AddRange(_rows);
        await connected.SaveChangesAsync(Stop);
        _rows.Clear();
    }

    private async Task<List<WatchSummary>> ListAsync(string person = "person-1")
    {
        await SaveAsync();
        return (await Client(person, "Member").GetFromJsonAsync<List<WatchSummary>>("/api/product-watches", Stop))!;
    }

    private HttpClient Client(string person, string group)
    {
        var client = factory.WithWebHostBuilder(host => host.ConfigureTestServices(services => services
            .AddSingleton<IPounceDatabase>(database).AddSingleton<IPriceSource>(new FakeSearch(_ => [])))).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.Token([group], person: person));
        return client;
    }
}
