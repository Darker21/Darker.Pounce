using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pounce.Api.Alerts;
using Pounce.Core.Alerts;
using Pounce.Core.Data;
using Pounce.Tests.Data;

namespace Pounce.Tests.Alerts;

public sealed class PostgresAlertDestinationsTests(ApiFactory factory, PostgresTestDatabase database)
    : AlertDestinationsTests(factory, database), IClassFixture<ApiFactory>, IClassFixture<PostgresTestDatabase>;

public sealed class DsqlAlertDestinationsTests(ApiFactory factory, DsqlTestDatabase database)
    : AlertDestinationsTests(factory, database), IClassFixture<ApiFactory>, IClassFixture<DsqlTestDatabase>;

public abstract class AlertDestinationsTests(ApiFactory factory, TestDatabase database) : IAsyncLifetime
{
    private static readonly DiscordApp App = new("client", "secret", "https://pounce.example/alerts/discord");

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2030, 1, 1, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Clock _clock = new();
    private readonly PretendDiscord _discord = new();

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await database.EmptyAsync();

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Someone_new_is_emailed_and_can_connect_discord()
    {
        var list = await ListAsync();

        Assert.Equal(new AlertDestinationList(true, new DiscordConnection(true, App.ConnectAddress, null)), list);
    }

    [Fact]
    public async Task Discord_is_not_offered_until_it_is_set_up()
    {
        var client = Client(discord: false);

        Assert.Equal(new DiscordConnection(false, null, null), (await client.GetFromJsonAsync<AlertDestinationList>("/api/alert-destinations", Stop))!.Discord);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/alert-destinations/discord", new { code = "c" }, Stop)).StatusCode);
    }

    [Fact]
    public async Task Connected_channel_is_saved_encrypted_and_sent_alerts_by_default()
    {
        var id = await ConnectAsync("https://discord.com/api/webhooks/1/first");

        Assert.Equal(id, (await ListAsync()).Discord.Id);
        await using var connected = await database.ConnectAsync(Stop);
        var owner = await connected.Users.SingleAsync(Stop);
        var saved = await connected.NotificationDestinations.SingleAsync(d => d.Type == ChannelType.Discord, Stop);
        Assert.Equal((owner.Id, "locked:https://discord.com/api/webhooks/1/first", true, true), (saved.OwnerId, saved.Settings, saved.IsDefault, saved.Enabled));
        Assert.True(await connected.NotificationDestinations.AnyAsync(d => d.OwnerId == owner.Id && d.Type == ChannelType.Email, Stop));
    }

    [Fact]
    public async Task Connecting_again_replaces_the_old_channel()
    {
        var first = await ConnectAsync("https://discord.com/api/webhooks/1/first");
        _clock.Now += TimeSpan.FromMinutes(5);
        var second = await ConnectAsync("https://discord.com/api/webhooks/1/second");

        Assert.Equal(second, (await ListAsync()).Discord.Id);
        await using var connected = await database.ConnectAsync(Stop);
        var old = await connected.NotificationDestinations.SingleAsync(d => d.Id == first, Stop);
        Assert.Equal((false, _clock.Now), (old.Enabled, old.DisconnectedAt));
        // It can't come back while the new one is connected.
        Assert.Equal(HttpStatusCode.Conflict, await SendAsync(HttpMethod.Post, $"/api/alert-destinations/{first}/undo-disconnect"));
    }

    [Fact]
    public async Task Code_discord_refuses_is_explained()
    {
        _discord.Answer = HttpStatusCode.BadRequest;

        var response = await Client().PostAsJsonAsync("/api/alert-destinations/discord", new { code = "old" }, Stop);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Try connecting again", await response.Content.ReadAsStringAsync(Stop));
        await using var connected = await database.ConnectAsync(Stop);
        Assert.False(await connected.NotificationDestinations.AnyAsync(d => d.Type == ChannelType.Discord, Stop));
    }

    [Fact]
    public async Task Empty_code_is_refused_without_asking_discord()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await Client().PostAsJsonAsync("/api/alert-destinations/discord", new { code = " " }, Stop)).StatusCode);
        Assert.Equal(0, _discord.Calls);
    }

    [Fact]
    public async Task Disconnecting_can_be_undone_for_a_minute()
    {
        var id = await ConnectAsync("https://discord.com/api/webhooks/1/first");

        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(HttpMethod.Delete, $"/api/alert-destinations/{id}"));
        Assert.Null((await ListAsync()).Discord.Id);
        _clock.Now += TimeSpan.FromSeconds(60);
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(HttpMethod.Post, $"/api/alert-destinations/{id}/undo-disconnect"));

        Assert.Equal(id, (await ListAsync()).Discord.Id);
    }

    [Fact]
    public async Task Undo_is_refused_after_a_minute_even_if_disconnected_twice()
    {
        var id = await ConnectAsync("https://discord.com/api/webhooks/1/first");
        await SendAsync(HttpMethod.Delete, $"/api/alert-destinations/{id}");
        _clock.Now += TimeSpan.FromSeconds(50);
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(HttpMethod.Delete, $"/api/alert-destinations/{id}"));
        _clock.Now += TimeSpan.FromSeconds(11);

        Assert.Equal(HttpStatusCode.Conflict, await SendAsync(HttpMethod.Post, $"/api/alert-destinations/{id}/undo-disconnect"));
        Assert.Null((await ListAsync()).Discord.Id);
    }

    [Fact]
    public async Task Someone_elses_channel_or_their_email_cannot_be_disconnected()
    {
        var theirs = await ConnectAsync("https://discord.com/api/webhooks/1/theirs", person: "person-2");
        await using var connected = await database.ConnectAsync(Stop);
        var email = await connected.NotificationDestinations.Where(d => d.Type == ChannelType.Email).Select(d => d.Id).SingleAsync(Stop);

        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(HttpMethod.Delete, $"/api/alert-destinations/{theirs}"));
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(HttpMethod.Post, $"/api/alert-destinations/{theirs}/undo-disconnect"));
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(HttpMethod.Delete, $"/api/alert-destinations/{email}", person: "person-2"));
        Assert.Null((await ListAsync()).Discord.Id);
        Assert.Equal(theirs, (await ListAsync("person-2")).Discord.Id);
    }

    private async Task<Guid> ConnectAsync(string webhook, string person = "person-1")
    {
        _discord.Webhook = webhook;
        var response = await Client(person: person).PostAsJsonAsync("/api/alert-destinations/discord", new { code = "the code" }, Stop);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Created>(Stop))!.Id;
    }

    private async Task<AlertDestinationList> ListAsync(string person = "person-1") =>
        (await Client(person: person).GetFromJsonAsync<AlertDestinationList>("/api/alert-destinations", Stop))!;

    private async Task<HttpStatusCode> SendAsync(HttpMethod method, string address, string person = "person-1")
    {
        using var request = new HttpRequestMessage(method, address);
        return (await Client(person: person).SendAsync(request, Stop)).StatusCode;
    }

    private HttpClient Client(bool discord = true, string person = "person-1")
    {
        var client = factory.WithWebHostBuilder(host => host.ConfigureTestServices(services =>
        {
            services.AddSingleton<IPounceDatabase>(database).AddSingleton<TimeProvider>(_clock);
            if (discord)
            {
                services.AddSingleton(App).AddSingleton(new Discord(new HttpClient(_discord))).AddSingleton<ISecretBox>(new PrefixBox());
            }
        })).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.Token(["Member"], person: person));
        return client;
    }

    private sealed record Created(Guid Id);

    private sealed class PrefixBox : ISecretBox
    {
        public Task<string> LockAsync(string secret, Guid ownerId, CancellationToken cancellationToken) => Task.FromResult($"locked:{secret}");
        public Task<string> OpenAsync(string locked, Guid ownerId, CancellationToken cancellationToken) => Task.FromResult(locked["locked:".Length..]);
    }

    private sealed class PretendDiscord : HttpMessageHandler
    {
        public HttpStatusCode Answer { get; set; } = HttpStatusCode.OK;
        public string Webhook { get; set; } = "";
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(Answer)
            {
                Content = new StringContent($$$"""{"webhook": {"url": "{{{Webhook}}}"}}""", Encoding.UTF8, "application/json"),
            });
        }
    }
}
