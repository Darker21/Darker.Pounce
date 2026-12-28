using System.Net;
using System.Text;
using Amazon.KeyManagementService;
using Amazon.KeyManagementService.Model;
using Amazon.Runtime;
using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Pounce.Core.Alerts;
using Pounce.Core.Data;
using Pounce.Tests.Data;

namespace Pounce.Tests.Alerts;

/// <summary>Never reaches Discord: every request goes to a pretend one.</summary>
public sealed class DiscordTests
{
    private const string Webhook = "https://discord.com/api/webhooks/123/token";
    private static readonly DiscordApp App = new("client id", "client secret", "https://pounce.example/alerts/discord");
    private readonly PretendDiscord _pretend = new();

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    private Discord Discord => new(new HttpClient(_pretend));

    [Fact]
    public void Connect_address_asks_only_for_a_webhook_and_comes_back_to_pounce()
    {
        Assert.Equal(
            "https://discord.com/oauth2/authorize?client_id=client%20id&response_type=code&scope=webhook.incoming&redirect_uri=https%3A%2F%2Fpounce.example%2Falerts%2Fdiscord",
            App.ConnectAddress);
    }

    [Fact]
    public async Task Code_is_swapped_for_the_channel_webhook_with_the_app_secret()
    {
        _pretend.Body = $$$"""{"access_token": "not kept", "webhook": {"id": "123", "url": "{{{Webhook}}}"}}""";

        Assert.Equal(Webhook, await Discord.ConnectAsync(App, "the code", Stop));

        var (method, address, body, authorization) = Assert.Single(_pretend.Requests);
        Assert.Equal((HttpMethod.Post, "https://discord.com/api/v10/oauth2/token"), (method, address));
        Assert.Equal("grant_type=authorization_code&code=the+code&redirect_uri=https%3A%2F%2Fpounce.example%2Falerts%2Fdiscord", body);
        Assert.Equal($"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes("client%20id:client%20secret"))}", authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task Refused_code_gives_no_webhook(HttpStatusCode refusal)
    {
        _pretend.Answer = refusal;

        Assert.Null(await Discord.ConnectAsync(App, "old code", Stop));
    }

    [Theory]
    [InlineData("""{"access_token": "x"}""")]
    [InlineData("""{"webhook": {"url": "https://example.com/api/webhooks/1/t"}}""")]
    public async Task Answer_without_a_discord_webhook_is_a_problem(string answer)
    {
        _pretend.Body = answer;

        await Assert.ThrowsAsync<HttpRequestException>(() => Discord.ConnectAsync(App, "code", Stop));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Webhook_that_has_gone_never_works(HttpStatusCode answer)
    {
        _pretend.Answer = answer;

        Assert.False(await Discord.PostAsync(Webhook, "Hello", Stop));
    }

    [Fact]
    public async Task Discord_being_down_is_tried_again()
    {
        _pretend.Answer = HttpStatusCode.TooManyRequests;

        await Assert.ThrowsAsync<HttpRequestException>(() => Discord.PostAsync(Webhook, "Hello", Stop));
    }

    [Theory]
    [InlineData("https://example.com/api/webhooks/1/t")]
    [InlineData("http://discord.com/api/webhooks/1/t")]
    [InlineData("https://discord.com.example/api/webhooks/1/t")]
    public async Task Nothing_is_sent_anywhere_but_discord(string stored)
    {
        Assert.False(await Discord.PostAsync(stored, "Hello", Stop));
        await Discord.DeleteAsync(stored, Stop);

        Assert.Empty(_pretend.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Webhook_is_deleted_by_its_own_address(HttpStatusCode answer)
    {
        _pretend.Answer = answer;

        await Discord.DeleteAsync(Webhook, Stop);

        Assert.Equal((HttpMethod.Delete, Webhook), (Assert.Single(_pretend.Requests).Method, _pretend.Requests[0].Address));
    }

    [Fact]
    public async Task Kms_ties_each_webhook_to_its_owner()
    {
        var kms = new PretendKms();
        var box = new KmsSecretBox(kms, "key");
        var owner = Guid.NewGuid();

        var locked = await box.LockAsync(Webhook, owner, Stop);

        Assert.DoesNotContain("token", locked);
        Assert.Equal(Webhook, await box.OpenAsync(locked, owner, Stop));
        Assert.All(kms.Contexts, context => Assert.Equal(owner.ToString(), context["owner"]));
    }

    [Fact]
    public async Task Connect_discord_is_left_out_until_everything_is_set()
    {
        var some = await SetUpAsync(new() { ["Discord:ClientId"] = "id", ["Discord:RedirectAddress"] = "https://x", ["Discord:ClientSecret"] = "secret" });
        var all = await SetUpAsync(new()
        {
            ["Discord:ClientId"] = "id",
            ["Discord:RedirectAddress"] = "https://x",
            ["Discord:KeyId"] = "key",
            ["Discord:ClientSecretParameter"] = "/secret",
        });
        var missing = await SetUpAsync(new() { ["Discord:ClientId"] = "id", ["Discord:RedirectAddress"] = "https://x", ["Discord:KeyId"] = "key", ["Discord:ClientSecretParameter"] = "/gone" });

        Assert.Null(some.GetService<DiscordApp>());
        Assert.Equal("secret from aws", all.GetRequiredService<DiscordApp>().ClientSecret);
        Assert.Null(missing.GetService<DiscordApp>());
        // Pasting a webhook needs only the key.
        Assert.Null(some.GetService<Discord>());
        Assert.NotNull(missing.GetService<Discord>());
    }

    [Theory]
    [InlineData("Email", typeof(EmailChannel))]
    [InlineData("Discord", typeof(DiscordChannel))]
    public void Each_lambda_sends_through_its_own_channel_only(string channel, Type expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Login:UserPoolId"] = "pool",
            ["Email:From"] = "alerts@example.com",
            ["Discord:KeyId"] = "key",
        }).Build();
        var services = new ServiceCollection().AddAlertChannel(channel, configuration);

        var channels = services.Where(s => s.ServiceType == typeof(IAlertChannel)).ToList();
        Assert.Equal(expected, Assert.Single(channels).ImplementationType);
        Assert.Contains(services, s => s.ServiceType == typeof(AlertSender));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddAlertChannel("Pigeon", configuration));
    }

    private static async Task<ServiceProvider> SetUpAsync(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return (await new ServiceCollection().AddDiscordConnectAsync(configuration, () => new PretendParameters())).BuildServiceProvider();
    }

    private sealed class PretendDiscord : HttpMessageHandler
    {
        public HttpStatusCode Answer { get; set; } = HttpStatusCode.OK;
        public string Body { get; set; } = "";
        public List<(HttpMethod Method, string Address, string? Body, string? Authorization)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method, request.RequestUri!.ToString(),
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken), request.Headers.Authorization?.ToString()));
            return new HttpResponseMessage(Answer) { Content = new StringContent(Body, Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>Never reaches AWS. "Encrypts" by reversing, which is enough to see it's not stored as it was.</summary>
    private sealed class PretendKms() : AmazonKeyManagementServiceClient(new AnonymousAWSCredentials(), Amazon.RegionEndpoint.EUWest2)
    {
        public List<Dictionary<string, string>> Contexts { get; } = [];

        public override Task<EncryptResponse> EncryptAsync(EncryptRequest request, CancellationToken cancellationToken = default)
        {
            Contexts.Add(request.EncryptionContext);
            return Task.FromResult(new EncryptResponse { CiphertextBlob = new MemoryStream([.. request.Plaintext.ToArray().Reverse()]) });
        }

        public override Task<DecryptResponse> DecryptAsync(DecryptRequest request, CancellationToken cancellationToken = default)
        {
            Contexts.Add(request.EncryptionContext);
            return Task.FromResult(new DecryptResponse { Plaintext = new MemoryStream([.. request.CiphertextBlob.ToArray().Reverse()]) });
        }
    }

    /// <summary>Never reaches AWS.</summary>
    private sealed class PretendParameters() : AmazonSimpleSystemsManagementClient(new AnonymousAWSCredentials(), Amazon.RegionEndpoint.EUWest2)
    {
        public override Task<GetParameterResponse> GetParameterAsync(GetParameterRequest request, CancellationToken cancellationToken = default) =>
            request is { Name: "/secret", WithDecryption: true }
                ? Task.FromResult(new GetParameterResponse { Parameter = new Parameter { Value = " secret from aws\n" } })
                : throw new ParameterNotFoundException("Gone");
    }
}

public sealed class PostgresDiscordCleanupTests(PostgresTestDatabase database) : DiscordCleanupTests(database), IClassFixture<PostgresTestDatabase>;

public sealed class DsqlDiscordCleanupTests(DsqlTestDatabase database) : DiscordCleanupTests(database), IClassFixture<DsqlTestDatabase>;

public abstract class DiscordCleanupTests(TestDatabase database) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2030, 1, 1, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await database.EmptyAsync();

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Webhook_is_deleted_once_disconnecting_can_no_longer_be_undone()
    {
        var old = await DestinationAsync("old", Now.AddSeconds(-61));
        var recent = await DestinationAsync("recent", Now.AddSeconds(-59));
        var connected = await DestinationAsync("connected", null);
        var deleting = new Deleting();

        await CleanUpAsync(deleting);
        await CleanUpAsync(deleting);

        Assert.Equal(["https://discord.com/api/webhooks/1/old"], deleting.Addresses);
        await using var connection = await database.ConnectAsync(Stop);
        var settings = await connection.NotificationDestinations.ToDictionaryAsync(d => d.Id, d => d.Settings, Stop);
        Assert.Equal((null, "https://discord.com/api/webhooks/1/recent", "https://discord.com/api/webhooks/1/connected"),
            (settings[old], settings[recent], settings[connected]));
    }

    [Fact]
    public async Task Webhook_that_could_not_be_deleted_is_tried_next_round()
    {
        var old = await DestinationAsync("old", Now.AddHours(-1));

        await CleanUpAsync(new Deleting { Answer = HttpStatusCode.InternalServerError });

        await using var connection = await database.ConnectAsync(Stop);
        Assert.NotNull((await connection.NotificationDestinations.SingleAsync(d => d.Id == old, Stop)).Settings);
    }

    [Fact]
    public async Task Pasted_webhook_is_forgotten_but_never_deleted_in_discord()
    {
        var pasted = await DestinationAsync("pasted", Now.AddSeconds(-61), pasted: true);
        var deleting = new Deleting();

        await CleanUpAsync(deleting);

        Assert.Empty(deleting.Addresses);
        await using var connection = await database.ConnectAsync(Stop);
        Assert.Null((await connection.NotificationDestinations.SingleAsync(d => d.Id == pasted, Stop)).Settings);
    }

    private async Task CleanUpAsync(Deleting deleting) =>
        await new DiscordCleanup(database, new Discord(new HttpClient(deleting)), new SameBox(), new StoppedClock(Now), NullLogger<DiscordCleanup>.Instance)
            .RunAsync(Stop);

    private async Task<Guid> DestinationAsync(string name, DateTimeOffset? disconnectedAt, bool? pasted = null)
    {
        await using var connection = await database.ConnectAsync(Stop);
        var destination = new NotificationDestination
        {
            OwnerId = Guid.NewGuid(),
            Type = ChannelType.Discord,
            Name = name,
            Settings = $"https://discord.com/api/webhooks/1/{name}",
            Enabled = disconnectedAt is null,
            DisconnectedAt = disconnectedAt,
            Pasted = pasted,
            CreatedAt = Now.AddDays(-1),
        };
        connection.Add(destination);
        await connection.SaveChangesAsync(Stop);
        return destination.Id;
    }

    private sealed class StoppedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class SameBox : ISecretBox
    {
        public Task<string> LockAsync(string secret, Guid ownerId, CancellationToken cancellationToken) => Task.FromResult(secret);
        public Task<string> OpenAsync(string locked, Guid ownerId, CancellationToken cancellationToken) => Task.FromResult(locked);
    }

    private sealed class Deleting : HttpMessageHandler
    {
        public HttpStatusCode Answer { get; init; } = HttpStatusCode.NoContent;
        public List<string> Addresses { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Delete, request.Method);
            Addresses.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(Answer));
        }
    }
}
