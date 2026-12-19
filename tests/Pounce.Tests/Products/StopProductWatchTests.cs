using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pounce.Api.Products;
using Pounce.Core.Data;
using Pounce.Core.Sources;
using Pounce.Tests.Data;
using Pounce.Tests.Sources;

namespace Pounce.Tests.Products;

public sealed class PostgresStopProductWatchTests(ApiFactory factory, PostgresTestDatabase database)
    : StopProductWatchTests(factory, database), IClassFixture<ApiFactory>, IClassFixture<PostgresTestDatabase>;

public sealed class DsqlStopProductWatchTests(ApiFactory factory, DsqlTestDatabase database)
    : StopProductWatchTests(factory, database), IClassFixture<ApiFactory>, IClassFixture<DsqlTestDatabase>;

public abstract class StopProductWatchTests(ApiFactory factory, TestDatabase database) : IAsyncLifetime
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2030, 1, 1, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Clock _clock = new();
    private readonly Shop _shop = new() { Name = "Amazon", Source = "search", ExternalId = "a" };

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.EmptyAsync();
        await using var connected = await database.ConnectAsync(Stop);
        connected.Add(_shop);
        await connected.SaveChangesAsync(Stop);
    }

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Stopped_watch_leaves_the_list_and_undo_puts_it_back_as_it_was()
    {
        var before = await AddAsync("Kettle", "1", "2");

        Assert.Equal(HttpStatusCode.NoContent, await StopAsync(before.Id));
        Assert.Empty(await ListAsync());

        _clock.Now += TimeSpan.FromSeconds(60);
        Assert.Equal(HttpStatusCode.NoContent, await UndoAsync(before.Id));
        Assert.Equal(before, Assert.Single(await ListAsync()));
    }

    [Fact]
    public async Task Undo_is_refused_after_a_minute_even_if_it_was_stopped_twice()
    {
        var kettle = await AddAsync("Kettle", "1");
        await StopAsync(kettle.Id);
        _clock.Now += TimeSpan.FromSeconds(50);
        Assert.Equal(HttpStatusCode.NoContent, await StopAsync(kettle.Id));
        _clock.Now += TimeSpan.FromSeconds(11);

        Assert.Equal(HttpStatusCode.Conflict, await UndoAsync(kettle.Id));

        Assert.Empty(await ListAsync());
    }

    [Fact]
    public async Task Undoing_twice_is_harmless()
    {
        var kettle = await AddAsync("Kettle", "1");
        await StopAsync(kettle.Id);

        Assert.Equal(HttpStatusCode.NoContent, await UndoAsync(kettle.Id));
        Assert.Equal(HttpStatusCode.NoContent, await UndoAsync(kettle.Id));
    }

    [Fact]
    public async Task Another_persons_watch_looks_like_it_does_not_exist()
    {
        var kettle = await AddAsync("Kettle", "1");

        Assert.Equal(HttpStatusCode.NotFound, await StopAsync(kettle.Id, "person-2"));
        Assert.Equal(HttpStatusCode.NotFound, await StopAsync(Guid.NewGuid(), "person-2"));
        Assert.Single(await ListAsync());

        await StopAsync(kettle.Id);
        Assert.Equal(HttpStatusCode.NotFound, await UndoAsync(kettle.Id, "person-2"));
        Assert.Empty(await ListAsync());
    }

    [Fact]
    public async Task Person_without_a_role_cannot_stop_or_undo()
    {
        var kettle = await AddAsync("Kettle", "1");

        Assert.Equal(HttpStatusCode.Forbidden, await StopAsync(kettle.Id, group: "nobody"));
        Assert.Equal(HttpStatusCode.Forbidden, await UndoAsync(kettle.Id, group: "nobody"));
    }

    [Fact]
    public async Task Stopped_product_can_be_added_again_with_new_settings()
    {
        var old = await AddAsync("Old name", "1", "2");
        var other = await AddAsync("Also stopped", "3");
        await StopAsync(old.Id);
        await StopAsync(other.Id);

        var added = await AddAsync("New name", "2");

        Assert.Equal("New name", Assert.Single(await ListAsync()).Name);
        Assert.NotEqual(old.Id, added.Id);
        // Bringing the old one back as well would mean watching the same listing twice.
        Assert.Equal(HttpStatusCode.NotFound, await UndoAsync(old.Id));
        Assert.Equal(HttpStatusCode.NoContent, await UndoAsync(other.Id));
    }

    [Fact]
    public async Task Adding_a_product_again_leaves_other_peoples_stopped_watches_alone()
    {
        var theirs = await AddAsync("Theirs", "1", person: "person-2");
        await StopAsync(theirs.Id, "person-2");

        await AddAsync("Mine", "1");

        Assert.Equal(HttpStatusCode.NoContent, await UndoAsync(theirs.Id, "person-2"));
        Assert.Equal("Theirs", Assert.Single(await ListAsync("person-2")).Name);
    }

    [Fact]
    public async Task Watch_expires_after_90_days_and_renewing_starts_them_again()
    {
        var kettle = await AddAsync("Kettle", "1");

        _clock.Now += TimeSpan.FromDays(89);
        Assert.NotEqual(WatchStatus.Expired, Assert.Single(await ListAsync()).Status);
        Assert.Equal(HttpStatusCode.NoContent, await RenewAsync(kettle.Id));
        Assert.Equal(_clock.Now.AddDays(90), (await ShowAsync(kettle.Id)).ExpiresAt);

        _clock.Now += TimeSpan.FromDays(90);
        Assert.Equal(WatchStatus.Expired, Assert.Single(await ListAsync()).Status);
        Assert.Equal(HttpStatusCode.NoContent, await RenewAsync(kettle.Id));
        Assert.Equal(WatchStatus.Waiting, Assert.Single(await ListAsync()).Status);
    }

    [Fact]
    public async Task Prices_from_while_it_was_expired_are_never_shown()
    {
        var kettle = await AddAsync("Kettle", "1");
        await PriceAsync(100);
        // Someone else keeps the listing checked after this one expires.
        _clock.Now += TimeSpan.FromDays(90);
        await PriceAsync(50);
        await LostAsync();
        _clock.Now += TimeSpan.FromDays(5);

        var expired = await ShowAsync(kettle.Id);
        Assert.Equal((WatchStatus.Expired, 100m), (expired.Summary.Status, expired.Summary.BestPrice!.Amount));
        Assert.Equal([100m], expired.History.Select(day => day.Amount));
        Assert.False(Assert.Single(expired.Shops).NoLongerFound);

        await RenewAsync(kettle.Id);
        await RenewAsync(kettle.Id);
        var renewed = await ShowAsync(kettle.Id);
        Assert.Equal([100m], renewed.History.Select(day => day.Amount));
        Assert.Equal(WatchStatus.Waiting, renewed.Summary.Status);
        Assert.False(Assert.Single(renewed.Shops).NoLongerFound);

        _clock.Now += TimeSpan.FromDays(1);
        await PriceAsync(90);
        Assert.Equal([100m, 90m], (await ShowAsync(kettle.Id)).History.Select(day => day.Amount));
    }

    [Fact]
    public async Task Only_their_own_current_watch_can_be_renewed()
    {
        var kettle = await AddAsync("Kettle", "1");

        Assert.Equal(HttpStatusCode.NotFound, await RenewAsync(kettle.Id, "person-2"));
        Assert.Equal(HttpStatusCode.NotFound, await RenewAsync(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Forbidden, await RenewAsync(kettle.Id, group: "nobody"));
        await StopAsync(kettle.Id);
        Assert.Equal(HttpStatusCode.NotFound, await RenewAsync(kettle.Id));
    }

    [Fact]
    public async Task Adding_an_expired_product_again_suggests_renewing_it()
    {
        var kettle = await AddAsync("Kettle", "1");
        _clock.Now += TimeSpan.FromDays(91);

        var response = await PostAsync("Another", "1");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Http.HttpValidationProblemDetails>(Stop);
        Assert.Equal(["“Kettle” in your watch list is the same, but it’s expired. Renew that one instead"], Assert.Single(problem!.Errors).Value);

        // Once it's stopped it can be replaced, along with the record of its gaps.
        await RenewAsync(kettle.Id);
        await StopAsync(kettle.Id);
        await AddAsync("Another", "1");
        await using var connected = await database.ConnectAsync(Stop);
        Assert.Empty(connected.WatchPauses);
    }

    private async Task PriceAsync(decimal price)
    {
        await using var connected = await database.ConnectAsync(Stop);
        connected.Add(new PricePoint
        {
            ListingId = connected.Listings.Single().Id,
            CheckedAt = _clock.Now,
            Price = price,
            Currency = "GBP",
            Delivery = 0,
            Condition = Condition.New,
        });
        await connected.SaveChangesAsync(Stop);
    }

    private async Task LostAsync()
    {
        await using var connected = await database.ConnectAsync(Stop);
        connected.Listings.Single().NotFoundSince = _clock.Now;
        await connected.SaveChangesAsync(Stop);
    }

    private async Task<WatchDetails> ShowAsync(Guid id) => (await Client("person-1").GetFromJsonAsync<WatchDetails>($"/api/product-watches/{id}", Stop))!;

    private async Task<HttpStatusCode> RenewAsync(Guid id, string person = "person-1", string group = "Member") =>
        (await Client(person, group).PostAsync($"/api/product-watches/{id}/renew", null, Stop)).StatusCode;

    private Task<HttpResponseMessage> PostAsync(string name, params string[] listings) => PostAsync(name, "person-1", listings);

    private async Task<HttpResponseMessage> PostAsync(string name, string person, string[] listings) =>
        await Client(person).PostAsJsonAsync("/api/product-watches", new CreateProductWatchesRequest(
            Guid.NewGuid(), [new ProductWatchRequest(Guid.NewGuid(), name, 10, [.. listings.Select(id => new ConfirmedListing(_shop.Id, id))])]), Stop);

    private async Task<WatchSummary> AddAsync(string name, string listing, string? another = null, string person = "person-1")
    {
        var response = await PostAsync(name, person, another is null ? [listing] : [listing, another]);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return (await ListAsync(person)).Single(watch => watch.Name == name);
    }

    private async Task<HttpStatusCode> StopAsync(Guid id, string person = "person-1", string group = "Member") =>
        (await Client(person, group).DeleteAsync($"/api/product-watches/{id}", Stop)).StatusCode;

    private async Task<HttpStatusCode> UndoAsync(Guid id, string person = "person-1", string group = "Member") =>
        (await Client(person, group).PostAsync($"/api/product-watches/{id}/undo-stop", null, Stop)).StatusCode;

    private async Task<List<WatchSummary>> ListAsync(string person = "person-1") =>
        (await Client(person).GetFromJsonAsync<List<WatchSummary>>("/api/product-watches", Stop))!;

    private HttpClient Client(string person, string group = "Member")
    {
        var client = factory.WithWebHostBuilder(host => host.ConfigureTestServices(services => services
            .AddSingleton<IPounceDatabase>(database).AddSingleton<IPriceSource>(new FakeSearch(_ => [])).AddSingleton<TimeProvider>(_clock))).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.Token([group], person: person));
        return client;
    }
}
