using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pounce.Api.Products;
using Pounce.Core.Data;
using Pounce.Core.Sources;
using Pounce.Tests.Data;
using Pounce.Tests.Sources;

namespace Pounce.Tests.Products;

public sealed class PostgresAddProductWatchesTests(ApiFactory factory, PostgresTestDatabase database)
    : AddProductWatchesTests(factory, database), IClassFixture<ApiFactory>, IClassFixture<PostgresTestDatabase>;

public sealed class DsqlAddProductWatchesTests(ApiFactory factory, DsqlTestDatabase database)
    : AddProductWatchesTests(factory, database), IClassFixture<ApiFactory>, IClassFixture<DsqlTestDatabase>;

/// <summary>The same checks on both databases, because DSQL handles clashing writes differently.</summary>
public abstract class AddProductWatchesTests(ApiFactory factory, TestDatabase database) : IAsyncLifetime
{
    private readonly Shop _open = new() { Name = "Open shop", Source = "search", ExternalId = "open" };
    private readonly Shop _closed = new() { Name = "Closed shop", Source = "search", ExternalId = "closed", Enabled = false };

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.EmptyAsync();
        await SaveAsync(_open, _closed);
    }

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Someone_new_is_emailed_by_default_once()
    {
        await AcceptedAsync(await AddAsync([Product("Kettle", "1")]));
        await AcceptedAsync(await AddAsync([Product("Toaster", "2")]));

        await using var connected = await database.ConnectAsync(Stop);
        var owner = await connected.Users.SingleAsync(Stop);
        var email = await connected.NotificationDestinations.SingleAsync(Stop);
        Assert.Equal((owner.Id, ChannelType.Email, true, true), (email.OwnerId, email.Type, email.IsDefault, email.Enabled));
    }

    [Fact]
    public async Task Several_products_are_saved_together_and_checked_next_round()
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        await AcceptedAsync(await AddAsync([Product(" Kettle ", "1", "2"), Product("Toaster", "3")]));

        await using var connected = await database.ConnectAsync(Stop);
        var owner = await connected.Users.SingleAsync(Stop);
        Assert.Equal("person-1", owner.LoginId);
        var watches = await connected.ProductWatches.OrderBy(w => w.Name).ToListAsync(Stop);
        Assert.Equal([("Kettle", 12.99m), ("Toaster", 12.99m)], watches.Select(w => (w.Name, w.TargetPrice)));
        Assert.All(watches, watch => Assert.Equal(owner.Id, watch.OwnerId));
        Assert.All(watches, watch => Assert.Equal(TimeSpan.FromDays(90), watch.ExpiresAt - watch.CreatedAt));
        var listings = await connected.Listings.ToListAsync(Stop);
        Assert.Equal(["1", "2", "3"], listings.Select(l => l.ExternalId).Order());
        Assert.All(listings, listing => Assert.InRange(listing.NextCheckAt!.Value, before, DateTimeOffset.UtcNow.AddSeconds(1)));
        var kettle = await connected.WatchListings.Where(l => l.WatchId == watches[0].Id).ToListAsync(Stop);
        Assert.Equal(2, kettle.Count);
        Assert.All(kettle, listing => Assert.Equal((owner.Id, 1), (listing.OwnerId, listing.PackSize)));
    }

    [Fact]
    public async Task Same_request_sent_again_changes_nothing()
    {
        var request = new CreateProductWatchesRequest(Guid.NewGuid(), [Product("Kettle", "1")]);

        await AcceptedAsync(await SendAsync(request));
        await AcceptedAsync(await SendAsync(request));

        Assert.Equal(1, await CountAsync(c => c.ProductWatches));
    }

    [Fact]
    public async Task Same_request_sent_many_times_at_once_is_saved_once()
    {
        var request = new CreateProductWatchesRequest(Guid.NewGuid(), [Product("Kettle", "1"), Product("Toaster", "2")]);

        foreach (var response in await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SendAsync(request)))) await AcceptedAsync(response);

        Assert.Equal(2, await CountAsync(c => c.ProductWatches));
        Assert.Equal(1, await CountAsync(c => c.Users));
    }

    [Fact]
    public async Task Watching_a_listing_twice_is_refused_and_nothing_else_is_saved()
    {
        await AcceptedAsync(await AddAsync([Product("My kettle", "1")]));
        var again = Product("Another kettle", "1");
        var request = new CreateProductWatchesRequest(Guid.NewGuid(), [Product("Toaster", "2"), again]);

        var problems = await RefusedAsync(await SendAsync(request));

        Assert.Equal(["You already watch this as “My kettle”"], Assert.Single(problems, p => p.Key == again.ClientId.ToString()).Value);
        Assert.Single(problems);
        Assert.Equal(1, await CountAsync(c => c.ProductWatches));
        Assert.Equal(1, await CountAsync(c => c.Listings));
        // A refused request must not count as saved, or sending it again would look like it worked.
        Assert.Single(await RefusedAsync(await SendAsync(request)));
    }

    [Fact]
    public async Task People_can_watch_the_same_listing_without_learning_about_each_other()
    {
        var alone = await AddAsync([Product("Secret plans", "1")], person: "person-1");
        var shared = await AddAsync([Product("Kettle", "1")], person: "person-2");

        await AcceptedAsync(alone);
        await AcceptedAsync(shared);
        Assert.Equal(1, await CountAsync(c => c.Listings));
        Assert.Equal(2, await CountAsync(c => c.ProductWatches));
        var problem = Assert.Single(await RefusedAsync(await AddAsync([Product("Kettle again", "1")], person: "person-2")));
        Assert.Equal(["You already watch this as “Kettle”"], problem.Value);
    }

    [Fact]
    public async Task Same_request_id_from_two_people_saves_both()
    {
        var request = new CreateProductWatchesRequest(Guid.NewGuid(), [Product("Kettle", "1")]);

        await AcceptedAsync(await SendAsync(request, "person-1"));
        await AcceptedAsync(await SendAsync(request, "person-2"));

        Assert.Equal(2, await CountAsync(c => c.ProductWatches));
    }

    [Fact]
    public async Task Listing_already_being_checked_keeps_its_time_and_a_stopped_one_starts()
    {
        var due = new DateTimeOffset(2030, 1, 1, 9, 0, 0, TimeSpan.Zero);
        await SaveAsync(
            new Listing { ShopId = _open.Id, Source = "search", ExternalId = "1", NextCheckAt = due },
            new Listing { ShopId = _open.Id, Source = "search", ExternalId = "2" });

        await AcceptedAsync(await AddAsync([Product("Kettle", "1", "2")]));

        await using var connected = await database.ConnectAsync(Stop);
        var listings = await connected.Listings.ToDictionaryAsync(l => l.ExternalId, l => l.NextCheckAt, Stop);
        Assert.Equal(2, listings.Count);
        Assert.Equal(due, listings["1"]);
        Assert.NotNull(listings["2"]);
    }

    [Fact]
    public async Task Shop_that_is_closed_unknown_or_cannot_be_searched_is_refused()
    {
        var typed = new Shop { Name = "Typed in", Source = "manual", ExternalId = "typed" };
        await SaveAsync(typed);

        foreach (var shop in new[] { _closed.Id, typed.Id, Guid.NewGuid() })
        {
            var product = new ProductWatchRequest(Guid.NewGuid(), "Kettle", 10, [new ConfirmedListing(shop, "1")]);
            var problem = Assert.Single(await RefusedAsync(await AddAsync([product])));
            Assert.Equal((product.ClientId.ToString(), "This shop isn’t available any more. Choose another match"), (problem.Key, problem.Value[0]));
        }
        Assert.Equal(0, await CountAsync(c => c.Listings));
    }

    [Theory]
    [InlineData("", 10, "1", "Enter a name of up to 200 characters")]
    [InlineData("long", 10, "1", "Enter a name of up to 200 characters")]
    [InlineData("Kettle", 0, "1", "Enter a target price above £0 and up to £100,000, in pounds and pence")]
    [InlineData("Kettle", 100000.01, "1", "Enter a target price above £0 and up to £100,000, in pounds and pence")]
    [InlineData("Kettle", 9.999, "1", "Enter a target price above £0 and up to £100,000, in pounds and pence")]
    [InlineData("Kettle", 10, null, "Choose between 1 and 20 matches")]
    [InlineData("Kettle", 10, "", "Choose between 1 and 20 matches")]
    [InlineData("Kettle", 10, "1&domain=US", "Choose between 1 and 20 matches")]
    public async Task Mistakes_are_explained_next_to_the_right_product(string name, double target, string? listing, string expected)
    {
        var wrong = new ProductWatchRequest(
            Guid.NewGuid(), name == "long" ? new string('a', 201) : name, (decimal)target, listing is null ? [] : [new ConfirmedListing(_open.Id, listing)]);

        var problem = Assert.Single(await RefusedAsync(await AddAsync([Product("Toaster", "2"), wrong])));

        Assert.Equal(wrong.ClientId.ToString(), problem.Key);
        Assert.Equal([expected], problem.Value);
        Assert.Equal(0, await CountAsync(c => c.ProductWatches));
    }

    [Fact]
    public async Task Two_products_in_one_request_cannot_share_a_match()
    {
        var second = Product("Also a kettle", "1");

        var problem = Assert.Single(await RefusedAsync(await AddAsync([Product("Kettle", "1"), second])));

        Assert.Equal((second.ClientId.ToString(), "This has the same match as “Kettle”"), (problem.Key, problem.Value[0]));
    }

    [Fact]
    public async Task Request_as_a_whole_must_make_sense()
    {
        var kettle = Product("Kettle", "1");
        Assert.Contains("requestId", (await RefusedAsync(await SendAsync(new(Guid.Empty, [kettle])))).Keys);
        foreach (var products in new IReadOnlyList<ProductWatchRequest?>?[]
            { null, [], [null], [kettle, kettle], [.. Enumerable.Range(0, 26).Select(i => Product("Kettle", $"{i}"))] })
            Assert.Contains("products", (await RefusedAsync(await SendAsync(new(Guid.NewGuid(), products)))).Keys);

        await AcceptedAsync(await AddAsync([.. Enumerable.Range(0, 25).Select(i => Product("Kettle", $"{i}"))]));
    }

    [Fact]
    public async Task Person_without_a_role_cannot_add_anything()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(new(Guid.NewGuid(), [Product("Kettle", "1")]), group: "nobody")).StatusCode);

        Assert.Equal(0, await CountAsync(c => c.Users));
    }

    private ProductWatchRequest Product(string name, params string[] listings) =>
        new(Guid.NewGuid(), name, 12.99m, [.. listings.Select(id => new ConfirmedListing(_open.Id, id))]);

    private Task<HttpResponseMessage> AddAsync(IReadOnlyList<ProductWatchRequest?> products, string person = "person-1") =>
        SendAsync(new CreateProductWatchesRequest(Guid.NewGuid(), products), person);

    private async Task<HttpResponseMessage> SendAsync(CreateProductWatchesRequest request, string person = "person-1", string group = "Member")
    {
        var client = factory.WithWebHostBuilder(host => host.ConfigureTestServices(services => services
            .AddSingleton<IPounceDatabase>(database).AddSingleton<IPriceSource>(new FakeSearch(_ => [])))).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.Token([group], person: person));
        return await client.PostAsJsonAsync("/api/product-watches", request, Stop);
    }

    private static async Task AcceptedAsync(HttpResponseMessage response) =>
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Stop)}");

    private static async Task<Dictionary<string, string[]>> RefusedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Stop)).GetProperty("errors").Deserialize<Dictionary<string, string[]>>()!;
    }

    private async Task SaveAsync(params object[] rows)
    {
        await using var connected = await database.ConnectAsync(Stop);
        connected.AddRange(rows);
        await connected.SaveChangesAsync(Stop);
    }

    private async Task<int> CountAsync<T>(Func<PounceContext, IQueryable<T>> rows)
    {
        await using var connected = await database.ConnectAsync(Stop);
        return await rows(connected).CountAsync(Stop);
    }
}
