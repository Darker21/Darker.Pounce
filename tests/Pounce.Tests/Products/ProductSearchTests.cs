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

public sealed class ProductSearchTests(ApiFactory factory, PostgresTestDatabase database)
    : IClassFixture<ApiFactory>, IClassFixture<PostgresTestDatabase>, IAsyncLifetime
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.EmptyAsync();
        await using var connected = await database.ConnectAsync(Stop);
        connected.AddRange(
            new Shop { Name = "Test shop", Source = "search", ExternalId = "open" },
            new Shop { Name = "Closed shop", Source = "search", ExternalId = "closed", Enabled = false },
            new Shop { Name = "Typed in", Source = "manual", ExternalId = "typed" });
        await connected.SaveChangesAsync(Stop);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Search_returns_matches_from_shops_that_are_open_and_searchable()
    {
        var source = new FakeSearch(query =>
            [new(new(new ShopRef("open"), "1"), $"A {query.Name}", 12.99m, new Uri("https://shop.example/1"))]);

        var response = await SearchAsync(source, "  kettle ");

        var shop = Assert.Single((await response.Content.ReadFromJsonAsync<List<ShopResults>>(Stop))!);
        Assert.Equal(("Test shop", null), (shop.Shop, shop.Problem));
        Assert.Equal([new Match("1", "A kettle", 12.99m, new Uri("https://shop.example/1"))], shop.Matches);
        Assert.Equal([("kettle", "open")], source.Asked);
    }

    [Fact]
    public async Task Search_marks_what_they_already_watch_and_nothing_about_anyone_else()
    {
        User me = new() { LoginId = "person-1" }, other = new() { LoginId = "person-2" };
        await using (var connected = await database.ConnectAsync(Stop))
        {
            connected.AddRange(me, other);
            var shop = connected.Shops.Single(s => s.ExternalId == "open").Id;
            void Watch(User owner, string name, string listing, bool stopped = false)
            {
                var watch = new ProductWatch
                {
                    OwnerId = owner.Id,
                    Name = name,
                    TargetPrice = 1,
                    CreatedAt = DateTimeOffset.UtcNow,
                    ExpiresAt = DateTimeOffset.UtcNow.AddDays(1),
                    StoppedAt = stopped ? DateTimeOffset.UtcNow : null,
                };
                var found = new Listing { ShopId = shop, Source = "search", ExternalId = listing };
                connected.AddRange(watch, found, new WatchListing { OwnerId = owner.Id, WatchId = watch.Id, ListingId = found.Id });
            }
            Watch(me, "My kettle", "mine");
            Watch(me, "Old kettle", "stopped", stopped: true);
            Watch(other, "Secret plans", "theirs");
            await connected.SaveChangesAsync(Stop);
        }
        var source = new FakeSearch(_ => [.. new[] { "mine", "stopped", "theirs", "new" }.Select(id => new ListingCandidate(new(new ShopRef("open"), id), id))]);

        var response = await SearchAsync(source, "kettle");

        var matches = Assert.Single((await response.Content.ReadFromJsonAsync<List<ShopResults>>(Stop))!).Matches;
        Assert.Equal([("mine", "My kettle"), ("stopped", null), ("theirs", null), ("new", null)], matches.Select(m => (m.ExternalId, m.Watched?.Name)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ab  ")]
    [InlineData("too long")]
    public async Task Search_that_cannot_work_uses_no_requests(string? text)
    {
        var source = new FakeSearch(_ => []);

        var response = await SearchAsync(source, text == "too long" ? new string('a', 201) : text);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Enter between 3 and 200 characters", await response.Content.ReadAsStringAsync(Stop));
        Assert.Empty(source.Asked);
    }

    [Fact]
    public async Task Searches_can_use_the_whole_limit_and_then_say_why_they_stopped()
    {
        var source = new FakeSearch(_ => []) { MonthlyRequests = 5 };

        for (var i = 0; i < 5; i++) Assert.Null(await ProblemAsync(source));

        Assert.Equal("Pounce has no searches left for this shop this month", await ProblemAsync(source));
        Assert.Equal(5, source.Asked.Count);
    }

    [Fact]
    public async Task Broken_shop_is_explained_without_the_details() =>
        Assert.Equal("This shop isn’t answering. Try again in a few minutes",
            await ProblemAsync(new FakeSearch(_ => throw new HttpRequestException("https://shop.example/?key=secret"))));

    [Fact]
    public async Task Person_without_a_role_cannot_search()
    {
        var source = new FakeSearch(_ => []);

        Assert.Equal(HttpStatusCode.Forbidden, (await SearchAsync(source, "kettle", group: "nobody")).StatusCode);

        Assert.Empty(source.Asked);
    }

    private async Task<string?> ProblemAsync(FakeSearch source) =>
        Assert.Single((await (await SearchAsync(source, "kettle")).Content.ReadFromJsonAsync<List<ShopResults>>(Stop))!).Problem;

    private async Task<HttpResponseMessage> SearchAsync(FakeSearch source, string? text, string group = "Member")
    {
        var client = factory.WithWebHostBuilder(host => host.ConfigureTestServices(services => services
            .AddSingleton<IPounceDatabase>(database).AddSingleton<IPriceSource>(source))).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.Token([group]));
        return await client.PostAsJsonAsync("/api/products/search", new SearchRequest(text), Stop);
    }
}
