using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pounce.Api.Alerts;
using Pounce.Core.Alerts;
using Pounce.Core.Data;
using Pounce.Tests.Data;

namespace Pounce.Tests.Alerts;

public sealed class PostgresNotificationBrowsersTests(ApiFactory factory, PostgresTestDatabase database)
    : NotificationBrowsersTests(factory, database), IClassFixture<ApiFactory>, IClassFixture<PostgresTestDatabase>;

public sealed class DsqlNotificationBrowsersTests(ApiFactory factory, DsqlTestDatabase database)
    : NotificationBrowsersTests(factory, database), IClassFixture<ApiFactory>, IClassFixture<DsqlTestDatabase>;

public abstract class NotificationBrowsersTests(ApiFactory factory, TestDatabase database) : IAsyncLifetime
{
    private const string Endpoint = "https://fcm.googleapis.com/fcm/send/the-address";

    // The right lengths, but not real keys.
    private static readonly string P256dh = new('A', 87);
    private static readonly string Auth = new('A', 22);

    private readonly Clock _clock = new();

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await database.EmptyAsync();

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Added_browsers_are_listed_by_name_and_their_addresses_are_locked()
    {
        var first = await AddAsync();
        await AddAsync();

        var list = await ListAsync();
        Assert.Equal("the public key", list.PublicKey);
        Assert.Equal([first with { Name = "Chrome on Windows" }, list.Browsers[1] with { Name = "Chrome on Windows 2" }], list.Browsers);
        Assert.DoesNotContain("the-address", await Client().GetStringAsync("/api/browsers", Stop));
        await using var connected = await database.ConnectAsync(Stop);
        var saved = await connected.NotificationBrowsers.SingleAsync(b => b.Id == first.Id, Stop);
        // Locked for its owner, by a pretend key.
        Assert.StartsWith($"locked for {saved.OwnerId}:", saved.Settings);
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/a", true)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/a", true)]
    [InlineData("https://wns2-db5p.notify.windows.com/w/?token=a", true)]
    [InlineData("https://web.push.apple.com/a", true)]
    [InlineData("http://fcm.googleapis.com/a", false)]
    [InlineData("https://fcm.googleapis.com:8443/a", false)]
    [InlineData("https://fcm.googleapis.com@evil.example/a", false)]
    [InlineData("https://fcm.googleapis.com.evil.example/a", false)]
    [InlineData("https://evilnotify.windows.com/a", false)]
    [InlineData("https://localhost/a", false)]
    [InlineData("not an address", false)]
    [InlineData(null, false)]
    public async Task Only_the_main_browsers_push_services_are_accepted(string? endpoint, bool accepted) =>
        Assert.Equal(accepted ? HttpStatusCode.Created : HttpStatusCode.BadRequest, (await SendAsync(endpoint, P256dh, Auth)).StatusCode);

    [Fact]
    public async Task Keys_and_names_must_be_sensible()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(Endpoint, "AAAA", Auth)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(Endpoint, P256dh, null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(Endpoint, P256dh, Auth, name: " ")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(Endpoint, P256dh, Auth, name: new('a', 51))).StatusCode);
        Assert.Empty((await ListAsync()).Browsers);
    }

    [Fact]
    public async Task Removing_can_be_undone_for_a_minute()
    {
        var added = await AddAsync();

        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(HttpMethod.Delete, $"/api/browsers/{added.Id}"));
        Assert.Empty((await ListAsync()).Browsers);
        _clock.Now = _clock.Now.AddSeconds(60);
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(HttpMethod.Post, $"/api/browsers/{added.Id}/undo-remove"));
        Assert.Equal([added], (await ListAsync()).Browsers);

        await SendAsync(HttpMethod.Delete, $"/api/browsers/{added.Id}");
        _clock.Now = _clock.Now.AddSeconds(61);
        Assert.Equal(HttpStatusCode.Conflict, await SendAsync(HttpMethod.Post, $"/api/browsers/{added.Id}/undo-remove"));
    }

    [Fact]
    public async Task Someone_elses_browser_looks_like_one_that_does_not_exist()
    {
        var added = await AddAsync();

        Assert.Empty((await ListAsync("person-2")).Browsers);
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(HttpMethod.Delete, $"/api/browsers/{added.Id}", "person-2"));
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(HttpMethod.Post, $"/api/browsers/{added.Id}/undo-remove", "person-2"));
        Assert.Equal([added], (await ListAsync()).Browsers);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Nothing_can_be_added_until_both_keys_are_set(bool publicKey, bool box)
    {
        var client = Client(publicKey: publicKey, box: box);

        Assert.Null((await client.GetFromJsonAsync<BrowserList>("/api/browsers", Stop))!.PublicKey);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/browsers", new { name = "a" }, Stop)).StatusCode);
    }

    private async Task<AddedBrowser> AddAsync()
    {
        var response = await SendAsync(Endpoint, P256dh, Auth);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AddedBrowser>(Stop))!;
    }

    private Task<HttpResponseMessage> SendAsync(string? endpoint, string? p256dh, string? auth, string name = "Chrome on Windows") =>
        Client().PostAsJsonAsync("/api/browsers", new { name, endpoint, p256dh, auth }, Stop);

    private async Task<BrowserList> ListAsync(string person = "person-1") => (await Client(person).GetFromJsonAsync<BrowserList>("/api/browsers", Stop))!;

    private async Task<HttpStatusCode> SendAsync(HttpMethod method, string address, string person = "person-1")
    {
        using var request = new HttpRequestMessage(method, address);
        return (await Client(person).SendAsync(request, Stop)).StatusCode;
    }

    private HttpClient Client(string person = "person-1", bool publicKey = true, bool box = true)
    {
        var client = factory.WithWebHostBuilder(host =>
        {
            if (publicKey) host.UseSetting("Browser:PublicKey", "the public key");
            host.ConfigureTestServices(services =>
            {
                services.AddSingleton<IPounceDatabase>(database).AddSingleton<TimeProvider>(_clock);
                if (box) services.AddSingleton<ISecretBox>(new OwnersBox());
            });
        }).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.Token(["Member"], person: person));
        return client;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2030, 1, 1, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class OwnersBox : ISecretBox
    {
        public Task<string> LockAsync(string secret, Guid ownerId, CancellationToken cancellationToken) => Task.FromResult($"locked for {ownerId}:{secret}");
        public Task<string> OpenAsync(string locked, Guid ownerId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
