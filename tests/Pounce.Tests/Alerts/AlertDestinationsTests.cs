using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pounce.Api.Alerts;
using Pounce.Api.Products;
using Pounce.Core.Alerts;
using Pounce.Core.Data;
using Pounce.Tests.Data;

namespace Pounce.Tests.Alerts;

public sealed class PostgresAlertDestinationsTests(ApiFactory factory, PostgresTestDatabase database)
    : AlertDestinationsTests(factory, database), IClassFixture<ApiFactory>, IClassFixture<PostgresTestDatabase>
{
    /// <summary>DSQL refuses the first save after the tables change. PostgreSQL can be made to give the same error.</summary>
    [Fact]
    public async Task Someone_new_can_paste_a_webhook_when_the_database_says_try_again()
    {
        await using var connected = await Database.ConnectAsync(TestContext.Current.CancellationToken);
        // A sequence keeps counting when a save is refused, so only the first one is.
        await connected.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE tries;
            CREATE FUNCTION refuse_first() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF nextval('public.tries') = 1 THEN RAISE EXCEPTION 'try again' USING ERRCODE = '40001'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER refuse_first BEFORE INSERT ON pounce."user" FOR EACH ROW EXECUTE FUNCTION refuse_first();
            """, TestContext.Current.CancellationToken);
        try
        {
            Assert.Equal(HttpStatusCode.Created, (await PasteAsync("https://discord.com/api/webhooks/1/mine")).StatusCode);
        }
        finally
        {
            await connected.Database.ExecuteSqlRawAsync("DROP FUNCTION refuse_first CASCADE; DROP SEQUENCE tries;", CancellationToken.None);
        }
    }
}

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

    protected TestDatabase Database => database;

    private readonly Clock _clock = new();
    private readonly PretendDiscord _discord = new();
    private readonly PretendPublisher _publisher = new();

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

        Assert.Equal([new AlertDestination(null, "Email", "Email", true)], list.Destinations);
        Assert.Equal(new DiscordConnection(true, App.ConnectAddress, true), list.Discord);
    }

    [Fact]
    public async Task Discord_is_not_offered_until_it_is_set_up()
    {
        var client = Client(discord: false);

        Assert.Equal(new DiscordConnection(false, null, false), (await client.GetFromJsonAsync<AlertDestinationList>("/api/alert-destinations", Stop))!.Discord);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/alert-destinations/discord", new { code = "c" }, Stop)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/alert-destinations/discord/webhook", new { address = "a" }, Stop)).StatusCode);
    }

    [Theory]
    [InlineData(" https://discord.com/api/webhooks/1/mine_-A ")]
    [InlineData("https://discordapp.com/api/webhooks/1/mine_-A")]
    public async Task Pasted_webhook_is_tried_then_added_beside_the_others(string address)
    {
        var first = await ConnectAsync("https://discord.com/api/webhooks/1/first");
        _discord.Posted.Clear();

        var response = await PasteAsync(address);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.DoesNotContain("mine", await response.Content.ReadAsStringAsync(Stop));
        Assert.Equal(["https://discord.com/api/webhooks/1/mine_-A"], _discord.Posted);
        var added = (await ListAsync()).Destinations[2];
        Assert.Equal(("Discord 2", false), (added.Name, added.IsDefault));
        await using var connected = await database.ConnectAsync(Stop);
        var saved = await connected.NotificationDestinations.ToDictionaryAsync(d => d.Id, Stop);
        Assert.Equal(("locked:https://discord.com/api/webhooks/1/mine_-A", true), (saved[added.Id!.Value].Settings, saved[added.Id!.Value].Pasted));
        Assert.False(saved[first].Pasted);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://pounce.example/api/webhooks/1/token")]
    [InlineData("http://discord.com/api/webhooks/1/token")]
    [InlineData("https://discord.com.evil.example/api/webhooks/1/token")]
    [InlineData("https://discord.com@evil.example/api/webhooks/1/token")]
    [InlineData("https://discord.com/api/webhooks/../users")]
    [InlineData("https://discord.com/api/webhooks/1/../../users")]
    [InlineData("https://discord.com/api/webhooks/1/token?wait=true")]
    public async Task Anything_but_a_discord_webhook_is_never_called(string? address)
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await PasteAsync(address)).StatusCode);

        Assert.Empty(_discord.Posted);
        Assert.Empty(await ChannelsAsync());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized, HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.ServiceUnavailable, HttpStatusCode.InternalServerError)]
    public async Task Webhook_that_does_not_work_is_not_saved(HttpStatusCode discord, HttpStatusCode expected)
    {
        _discord.Answer = discord;

        Assert.Equal(expected, (await PasteAsync("https://discord.com/api/webhooks/1/gone")).StatusCode);

        Assert.Empty(await ChannelsAsync());
    }

    [Fact]
    public async Task Connected_channel_is_saved_encrypted_and_sent_alerts_by_default()
    {
        var id = await ConnectAsync("https://discord.com/api/webhooks/1/first");

        Assert.Equal(new AlertDestination(id, "Discord", "Discord", true), (await ListAsync()).Destinations[1]);
        await using var connected = await database.ConnectAsync(Stop);
        var owner = await connected.Users.SingleAsync(Stop);
        var saved = await connected.NotificationDestinations.SingleAsync(d => d.Type == ChannelType.Discord, Stop);
        Assert.Equal((owner.Id, "locked:https://discord.com/api/webhooks/1/first", true, true), (saved.OwnerId, saved.Settings, saved.IsDefault, saved.Enabled));
        Assert.True(await connected.NotificationDestinations.AnyAsync(d => d.OwnerId == owner.Id && d.Type == ChannelType.Email, Stop));
    }

    [Fact]
    public async Task Connecting_again_adds_a_channel_that_is_not_a_default()
    {
        var first = await ConnectAsync("https://discord.com/api/webhooks/1/first");
        _clock.Now += TimeSpan.FromMinutes(5);
        var second = await ConnectAsync("https://discord.com/api/webhooks/1/second");

        Assert.Equal(
            [new(first, "Discord", "Discord", true), new(second, "Discord", "Discord 2", false)],
            (await ListAsync()).Destinations.Skip(1));
        // One can go and come back without touching the other.
        await SendAsync(HttpMethod.Delete, $"/api/alert-destinations/{first}");
        Assert.Equal([second], await ChannelsAsync());
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(HttpMethod.Post, $"/api/alert-destinations/{first}/undo-disconnect"));
        Assert.Equal([first, second], await ChannelsAsync());
    }

    [Fact]
    public async Task Channel_can_be_renamed_and_email_turned_off_without_changing_anything_else()
    {
        var discord = await ConnectAsync("https://discord.com/api/webhooks/1/first");
        var email = await EmailAsync();

        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync(discord, new { name = "  Deals  " }));
        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync(email, new { isDefault = false }));

        Assert.Equal([new(email, "Email", "Email", false), new(discord, "Discord", "Deals", true)], (await ListAsync()).Destinations);
    }

    [Fact]
    public async Task Names_must_be_there_short_and_different()
    {
        var first = await ConnectAsync("https://discord.com/api/webhooks/1/first");
        await ConnectAsync("https://discord.com/api/webhooks/1/second");

        foreach (var name in new[] { " ", new string('a', 51), "discord 2", "Email" })
            Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync(first, new { name }));
        Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync(await EmailAsync(), new { name = "Mail" }));
        Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync(first, new { name = new string('a', 50) }));
    }

    [Fact]
    public async Task Someone_elses_or_a_disconnected_destination_cannot_be_changed()
    {
        var theirs = await ConnectAsync("https://discord.com/api/webhooks/1/theirs", person: "person-2");
        var mine = await ConnectAsync("https://discord.com/api/webhooks/1/mine");
        await SendAsync(HttpMethod.Delete, $"/api/alert-destinations/{mine}");

        Assert.Equal(HttpStatusCode.NotFound, await ChangeAsync(theirs, new { name = "Mine now", isDefault = false }));
        Assert.Equal(HttpStatusCode.NotFound, await ChangeAsync(mine, new { isDefault = false }));
        Assert.Equal(new AlertDestination(theirs, "Discord", "Discord", true), (await ListAsync("person-2")).Destinations[1]);
    }

    [Fact]
    public async Task Product_uses_the_defaults_until_it_chooses_and_can_choose_only_the_bell()
    {
        var discord = await ConnectAsync("https://discord.com/api/webhooks/1/first");
        var watch = await WatchAsync("person-1");
        Assert.Null(await ChoiceAsync(watch));

        Assert.Equal(HttpStatusCode.NoContent, await ChooseAsync(watch, [discord, discord]));
        Assert.Equal([discord], await ChoiceAsync(watch));
        Assert.Equal(HttpStatusCode.NoContent, await ChooseAsync(watch, []));
        Assert.Equal([], await ChoiceAsync(watch));
        Assert.Equal(HttpStatusCode.NoContent, await ChooseAsync(watch, null));
        Assert.Null(await ChoiceAsync(watch));
    }

    [Fact]
    public async Task Product_goes_back_to_the_defaults_if_everything_it_chose_is_disconnected()
    {
        var discord = await ConnectAsync("https://discord.com/api/webhooks/1/first");
        var watch = await WatchAsync("person-1");
        await ChooseAsync(watch, [discord]);

        await SendAsync(HttpMethod.Delete, $"/api/alert-destinations/{discord}");
        Assert.Null(await ChoiceAsync(watch));
        Assert.Equal(HttpStatusCode.BadRequest, await ChooseAsync(watch, [discord]));

        await SendAsync(HttpMethod.Post, $"/api/alert-destinations/{discord}/undo-disconnect");
        Assert.Equal([discord], await ChoiceAsync(watch));
    }

    [Fact]
    public async Task Nobody_can_use_someone_elses_destination_or_change_their_product()
    {
        var theirs = await ConnectAsync("https://discord.com/api/webhooks/1/theirs", person: "person-2");
        var theirWatch = await WatchAsync("person-2");
        var mine = await ConnectAsync("https://discord.com/api/webhooks/1/mine");
        var watch = await WatchAsync("person-1");
        var stopped = await WatchAsync("person-1", stopped: true);

        Assert.Equal(HttpStatusCode.BadRequest, await ChooseAsync(watch, [mine, theirs]));
        Assert.Equal(HttpStatusCode.BadRequest, await ChooseAsync(watch, [Guid.NewGuid()]));
        Assert.Null(await ChoiceAsync(watch));
        Assert.Equal(HttpStatusCode.NotFound, await ChooseAsync(theirWatch, []));
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(HttpMethod.Get, $"/api/product-watches/{theirWatch}/alert-destinations"));
        Assert.Equal(HttpStatusCode.NotFound, await ChooseAsync(stopped, []));
        Assert.Null(await ChoiceAsync(theirWatch, "person-2"));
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
        Assert.Empty(await ChannelsAsync());
        _clock.Now += TimeSpan.FromSeconds(60);
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(HttpMethod.Post, $"/api/alert-destinations/{id}/undo-disconnect"));

        Assert.Equal([id], await ChannelsAsync());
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
        Assert.Empty(await ChannelsAsync());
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
        Assert.Empty(await ChannelsAsync());
        Assert.Equal([theirs], await ChannelsAsync("person-2"));
    }

    [Fact]
    public async Task Test_is_published_to_its_channel_at_most_once_a_minute()
    {
        var discord = await ConnectAsync("https://discord.com/api/webhooks/1/first");
        var email = await EmailAsync();

        Assert.Equal(HttpStatusCode.Accepted, await SendAsync(HttpMethod.Post, $"/api/alert-destinations/{email}/test"));
        Assert.Equal(HttpStatusCode.Accepted, await SendAsync(HttpMethod.Post, $"/api/alert-destinations/{discord}/test"));
        _clock.Now += TimeSpan.FromSeconds(59);
        Assert.Equal(HttpStatusCode.TooManyRequests, await SendAsync(HttpMethod.Post, $"/api/alert-destinations/{email}/test"));
        _clock.Now += TimeSpan.FromSeconds(1);
        Assert.Equal(HttpStatusCode.Accepted, await SendAsync(HttpMethod.Post, $"/api/alert-destinations/{email}/test"));

        Assert.Equal([(email, ChannelType.Email), (discord, ChannelType.Discord), (email, ChannelType.Email)], _publisher.Tests);
    }

    [Fact]
    public async Task Someone_elses_or_a_disconnected_destination_cannot_be_tested()
    {
        var theirs = await ConnectAsync("https://discord.com/api/webhooks/1/theirs", person: "person-2");
        var mine = await ConnectAsync("https://discord.com/api/webhooks/1/mine");
        await SendAsync(HttpMethod.Delete, $"/api/alert-destinations/{mine}");

        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(HttpMethod.Post, $"/api/alert-destinations/{theirs}/test"));
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(HttpMethod.Post, $"/api/alert-destinations/{mine}/test"));
        Assert.Empty(_publisher.Tests);
    }

    [Fact]
    public async Task Test_that_could_not_be_published_says_so()
    {
        var discord = await ConnectAsync("https://discord.com/api/webhooks/1/first");
        _publisher.Works = false;

        var response = await Client().PostAsync($"/api/alert-destinations/{discord}/test", null, Stop);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("Try again in a minute", await response.Content.ReadAsStringAsync(Stop));
    }

    [Fact]
    public async Task Tests_need_somewhere_to_publish()
    {
        var discord = await ConnectAsync("https://discord.com/api/webhooks/1/first");

        var response = await Client(publishing: false).PostAsync($"/api/alert-destinations/{discord}/test", null, Stop);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("only be sent from the live site", await response.Content.ReadAsStringAsync(Stop));
    }

    private async Task<Guid> ConnectAsync(string webhook, string person = "person-1")
    {
        _discord.Webhook = webhook;
        var response = await Client(person: person).PostAsJsonAsync("/api/alert-destinations/discord", new { code = "the code" }, Stop);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Created>(Stop))!.Id;
    }

    protected Task<HttpResponseMessage> PasteAsync(string? address) =>
        Client().PostAsJsonAsync("/api/alert-destinations/discord/webhook", new { address }, Stop);

    private async Task<AlertDestinationList> ListAsync(string person = "person-1") =>
        (await Client(person: person).GetFromJsonAsync<AlertDestinationList>("/api/alert-destinations", Stop))!;

    private async Task<Guid> EmailAsync() => (await ListAsync()).Destinations[0].Id!.Value;

    private async Task<IEnumerable<Guid>> ChannelsAsync(string person = "person-1") =>
        (await ListAsync(person)).Destinations.Where(d => d.Type == "Discord").Select(d => d.Id!.Value);

    private async Task<HttpStatusCode> ChangeAsync(Guid id, object change) =>
        (await Client().PutAsJsonAsync($"/api/alert-destinations/{id}", change, Stop)).StatusCode;

    private async Task<HttpStatusCode> ChooseAsync(Guid watch, Guid[]? destinationIds) =>
        (await Client().PutAsJsonAsync($"/api/product-watches/{watch}/alert-destinations", new { destinationIds }, Stop)).StatusCode;

    private async Task<IReadOnlyList<Guid>?> ChoiceAsync(Guid watch, string person = "person-1") =>
        (await Client(person: person).GetFromJsonAsync<WatchDestinationChoice>($"/api/product-watches/{watch}/alert-destinations", Stop))!.DestinationIds;

    private async Task<Guid> WatchAsync(string person, bool stopped = false)
    {
        await using var connected = await database.ConnectAsync(Stop);
        var watch = new ProductWatch
        {
            OwnerId = await connected.Users.Where(u => u.LoginId == person).Select(u => u.Id).SingleAsync(Stop),
            Name = "Kettle",
            TargetPrice = 20,
            CreatedAt = _clock.Now,
            ExpiresAt = _clock.Now.AddDays(90),
            StoppedAt = stopped ? _clock.Now : null,
        };
        connected.Add(watch);
        await connected.SaveChangesAsync(Stop);
        return watch.Id;
    }

    private async Task<HttpStatusCode> SendAsync(HttpMethod method, string address, string person = "person-1")
    {
        using var request = new HttpRequestMessage(method, address);
        return (await Client(person: person).SendAsync(request, Stop)).StatusCode;
    }

    private HttpClient Client(bool discord = true, string person = "person-1", bool publishing = true)
    {
        var client = factory.WithWebHostBuilder(host => host.ConfigureTestServices(services =>
        {
            services.AddSingleton<IPounceDatabase>(database).AddSingleton<TimeProvider>(_clock);
            if (publishing) services.AddSingleton<IAlertPublisher>(_publisher);
            if (discord)
            {
                services.AddSingleton(App).AddSingleton(new Discord(new HttpClient(_discord))).AddSingleton<ISecretBox>(new PrefixBox());
            }
        })).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.Token(["Member"], person: person));
        return client;
    }

    private sealed record Created(Guid Id);

    private sealed class PretendPublisher : IAlertPublisher
    {
        public bool Works { get; set; } = true;
        public List<(Guid, ChannelType)> Tests { get; } = [];

        public Task PublishAsync(Guid deliveryId, ChannelType channel, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task PublishTestAsync(Guid destinationId, ChannelType channel, CancellationToken cancellationToken)
        {
            if (!Works) throw new HttpRequestException("Down");
            Tests.Add((destinationId, channel));
            return Task.CompletedTask;
        }
    }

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
        public List<string> Posted { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Posted.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(Answer)
            {
                Content = new StringContent($$$"""{"webhook": {"url": "{{{Webhook}}}"}}""", Encoding.UTF8, "application/json"),
            });
        }
    }
}
