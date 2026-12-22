using System.Net;
using System.Text.Json;
using Amazon.CognitoIdentityProvider;
using Amazon.CognitoIdentityProvider.Model;
using Amazon.Runtime;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Pounce.Core.Alerts;
using Pounce.Core.Data;
using Pounce.Tests.Data;

namespace Pounce.Tests.Alerts;

public sealed class PostgresAlertSendingTests(PostgresTestDatabase database)
    : AlertSendingTests(database), IClassFixture<PostgresTestDatabase>;

public sealed class DsqlAlertSendingTests(DsqlTestDatabase database)
    : AlertSendingTests(database), IClassFixture<DsqlTestDatabase>;

public abstract class AlertSendingTests(TestDatabase database) : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2030, 1, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly Shop _shop = new() { Name = "Amazon", Source = "test", ExternalId = "amazon" };
    private readonly FakeDirectory _directory = new();
    private readonly FakeEmail _email = new();
    private readonly FakeDiscord _discord = new();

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
    public async Task Price_alert_is_emailed_once_however_often_it_arrives()
    {
        var (watch, delivery) = await DeliveryAsync(new Alert
        {
            OwnerId = Guid.Empty,
            Type = AlertType.TargetPrice,
            Price = 19.5m,
            IncludesDelivery = false,
            CreatedAt = Start,
        });

        await SendAsync(delivery);
        await SendAsync(delivery);

        var sent = Assert.Single(_email.Sent);
        Assert.Equal("person@example.com", sent.To);
        Assert.Equal("Kettle is down to £19.50", sent.Subject);
        Assert.Equal($"Kettle reached your target: £19.50 at Amazon, delivery not included.\n\nSee it in Pounce: https://pounce.example/products/{watch.Id}",
            sent.Text.ReplaceLineEndings("\n"));
        var saved = await DeliveryStatusAsync(delivery);
        Assert.Equal((DeliveryStatus.Sent, 1, Start.AddHours(1)), (saved.Status, saved.Attempts, saved.SentAt));
    }

    [Theory]
    [InlineData(0, "No other shops are being checked daily.")]
    [InlineData(1, "1 other shop is still checked daily.")]
    public async Task Gone_listing_says_whether_other_shops_are_still_checked(int others, string expected)
    {
        var (_, delivery) = await DeliveryAsync(new Alert { OwnerId = Guid.Empty, Type = AlertType.ListingGone, CreatedAt = Start }, others);

        await SendAsync(delivery);

        var sent = Assert.Single(_email.Sent);
        Assert.Equal("Kettle is no longer found at Amazon", sent.Subject);
        Assert.StartsWith($"Pounce can no longer find Kettle at Amazon, so it now checks there weekly in case it comes back. {expected}", sent.Text);
    }

    [Fact]
    public async Task Failing_product_says_what_to_check()
    {
        var (_, delivery) = await DeliveryAsync(new Alert { OwnerId = Guid.Empty, Type = AlertType.ProductFailing, CreatedAt = Start });

        await SendAsync(delivery);

        var sent = Assert.Single(_email.Sent);
        Assert.Equal("Pounce can’t get a price for Kettle at Amazon", sent.Subject);
        Assert.Contains("stop watching it and add the right one", sent.Text);
    }

    [Fact]
    public async Task No_verified_address_fails_without_trying_again()
    {
        _directory.Address = null;
        var (_, delivery) = await DeliveryAsync(new Alert { OwnerId = Guid.Empty, Type = AlertType.TargetPrice, Price = 19, CreatedAt = Start });

        await SendAsync(delivery);
        await SendAsync(delivery);

        Assert.Empty(_email.Sent);
        Assert.Equal((DeliveryStatus.Failed, 1), ((await DeliveryStatusAsync(delivery)).Status, (await DeliveryStatusAsync(delivery)).Attempts));
    }

    [Fact]
    public async Task Failed_send_is_counted_and_thrown_so_lambda_tries_again()
    {
        _email.Works = false;
        var (_, delivery) = await DeliveryAsync(new Alert { OwnerId = Guid.Empty, Type = AlertType.TargetPrice, Price = 19, CreatedAt = Start });

        await Assert.ThrowsAsync<AmazonSimpleEmailServiceV2Exception>(() => SendAsync(delivery));

        var saved = await DeliveryStatusAsync(delivery);
        Assert.Equal((DeliveryStatus.Published, 1), (saved.Status, saved.Attempts));
    }

    [Fact]
    public async Task Discord_alert_is_posted_to_the_connected_channel_once()
    {
        var (watch, delivery) = await DeliveryAsync(
            new Alert { OwnerId = Guid.Empty, Type = AlertType.TargetPrice, Price = 19.5m, IncludesDelivery = true, CreatedAt = Start },
            channel: ChannelType.Discord, settings: "locked:https://discord.com/api/webhooks/1/secret");

        await SendAsync(delivery);
        await SendAsync(delivery);

        var posted = Assert.Single(_discord.Requests);
        Assert.Equal("https://discord.com/api/webhooks/1/secret", posted.Address);
        using var body = JsonDocument.Parse(posted.Body);
        Assert.Equal($"**Kettle is down to £19.50**\nKettle reached your target: £19.50 at Amazon.\nhttps://pounce.example/products/{watch.Id}",
            body.RootElement.GetProperty("content").GetString());
        Assert.Equal(0, body.RootElement.GetProperty("allowed_mentions").GetProperty("parse").GetArrayLength());
        Assert.Equal(DeliveryStatus.Sent, (await DeliveryStatusAsync(delivery)).Status);
        Assert.Empty(_email.Sent);
    }

    [Fact]
    public async Task Deleted_discord_webhook_fails_without_trying_again()
    {
        _discord.Answer = HttpStatusCode.NotFound;
        var (_, delivery) = await DeliveryAsync(new Alert { OwnerId = Guid.Empty, Type = AlertType.TargetPrice, Price = 19, CreatedAt = Start },
            channel: ChannelType.Discord, settings: "locked:https://discord.com/api/webhooks/1/secret");

        await SendAsync(delivery);
        await SendAsync(delivery);

        Assert.Single(_discord.Requests);
        Assert.Equal((DeliveryStatus.Failed, 1), ((await DeliveryStatusAsync(delivery)).Status, (await DeliveryStatusAsync(delivery)).Attempts));
    }

    [Fact]
    public async Task Destination_turned_off_since_it_was_published_is_not_sent()
    {
        var (_, delivery) = await DeliveryAsync(new Alert { OwnerId = Guid.Empty, Type = AlertType.TargetPrice, Price = 19, CreatedAt = Start },
            channel: ChannelType.Discord, settings: "locked:https://discord.com/api/webhooks/1/secret", enabled: false);

        await SendAsync(delivery);

        Assert.Empty(_discord.Requests);
        Assert.Equal(DeliveryStatus.Failed, (await DeliveryStatusAsync(delivery)).Status);
    }

    [Fact]
    public async Task Delivery_that_has_gone_is_ignored()
    {
        await SendAsync(Guid.NewGuid());

        Assert.Empty(_email.Sent);
    }

    [Fact]
    public void Sns_event_gives_each_delivery_and_its_trace()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        using var snsEvent = JsonDocument.Parse($$$$$"""
            {"Records": [
                {"Sns": {"Message": "{{{{{first}}}}}", "MessageAttributes": {"traceparent": {"Type": "String", "Value": "00-abc-def-01"}}}},
                {"Sns": {"Message": "{{{{{second}}}}}", "MessageAttributes": {"test": {"Type": "String", "Value": "true"}}}}
            ]}
            """);

        Assert.Equal([(first, "00-abc-def-01", false), (second, null, true)], SnsDeliveries.Read(snsEvent));
    }

    [Theory]
    [InlineData(ChannelType.Email)]
    [InlineData(ChannelType.Discord)]
    public async Task Test_is_sent_through_the_destinations_own_channel_without_saving_anything(ChannelType channel)
    {
        var (_, delivery) = await DeliveryAsync(new Alert { OwnerId = Guid.Empty, Type = AlertType.TargetPrice, Price = 19, CreatedAt = Start },
            channel: channel, settings: "locked:https://discord.com/api/webhooks/1/secret");
        var destination = await DestinationOfAsync(delivery);

        await TestAsync(destination);

        var text = channel == ChannelType.Email ? Assert.Single(_email.Sent).Text : Assert.Single(_discord.Requests).Body;
        Assert.Contains("This is a test.", text);
        Assert.Contains("https://pounce.example/alerts", text);
        Assert.Equal((DeliveryStatus.Published, 0), ((await DeliveryStatusAsync(delivery)).Status, (await DeliveryStatusAsync(delivery)).Attempts));
    }

    [Fact]
    public async Task Test_for_a_destination_turned_off_or_gone_sends_nothing()
    {
        var (_, delivery) = await DeliveryAsync(new Alert { OwnerId = Guid.Empty, Type = AlertType.TargetPrice, Price = 19, CreatedAt = Start },
            channel: ChannelType.Discord, settings: "locked:https://discord.com/api/webhooks/1/secret", enabled: false);

        await TestAsync(await DestinationOfAsync(delivery));
        await TestAsync(Guid.NewGuid());

        Assert.Empty(_discord.Requests);
    }

    [Fact]
    public async Task Test_without_a_verified_address_sends_nothing()
    {
        _directory.Address = null;
        var (_, delivery) = await DeliveryAsync(new Alert { OwnerId = Guid.Empty, Type = AlertType.TargetPrice, Price = 19, CreatedAt = Start });

        await TestAsync(await DestinationOfAsync(delivery));

        Assert.Empty(_email.Sent);
    }

    private async Task<Guid> DestinationOfAsync(Guid delivery) => (await DeliveryStatusAsync(delivery)).DestinationId;

    [Theory]
    [InlineData("true", "person@example.com")]
    [InlineData("false", null)]
    [InlineData(null, null)]
    public async Task Cognito_gives_only_a_verified_address(string? verified, string? expected)
    {
        var cognito = new FakeCognito(verified);

        Assert.Equal(expected, await new CognitoUserDirectory(cognito, "pool").VerifiedEmailAsync("login-1", Stop));
        Assert.Equal(("pool", "login-1"), cognito.Asked);
    }

    [Fact]
    public async Task Cognito_without_the_person_gives_no_address()
    {
        var cognito = new FakeCognito(verified: "true") { Missing = true };

        Assert.Null(await new CognitoUserDirectory(cognito, "pool").VerifiedEmailAsync("login-1", Stop));
    }

    [Fact]
    public async Task Ses_sends_plain_text_from_the_set_address()
    {
        var ses = new FakeSes();

        await new SesEmailSender(ses, "Pounce <alerts@example.com>").SendAsync("person@example.com", "Subject", "Text", Stop);

        var sent = Assert.Single(ses.Requests);
        Assert.Equal(("Pounce <alerts@example.com>", "person@example.com", "Subject", "Text"),
            (sent.FromEmailAddress, Assert.Single(sent.Destination.ToAddresses), sent.Content.Simple.Subject.Data, sent.Content.Simple.Body.Text.Data));
        Assert.Null(sent.Content.Simple.Body.Html);
    }

    private Task SendAsync(Guid delivery) => Sender().SendAsync(delivery, Stop);

    private Task TestAsync(Guid destination) => Sender().SendTestAsync(destination, Stop);

    private AlertSender Sender()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Website:Address"] = "https://pounce.example/" }).Build();
        IAlertChannel[] channels = [new EmailChannel(_directory, _email), new DiscordChannel(new Discord(new HttpClient(_discord)), new FakeBox())];
        return new AlertSender(database, channels, new StoppedClock(Start.AddHours(1)), configuration, NullLogger<AlertSender>.Instance);
    }

    /// <summary>A watch called Kettle at one shop, plus this many other shops still checked daily and one that's gone.</summary>
    private async Task<(ProductWatch Watch, Guid Delivery)> DeliveryAsync(
        Alert template, int otherShops = 0, ChannelType channel = ChannelType.Email, string? settings = null, bool enabled = true)
    {
        var owner = new User { LoginId = "login-1" };
        var watch = new ProductWatch { OwnerId = owner.Id, Name = "Kettle", TargetPrice = 20, CreatedAt = Start, ExpiresAt = Start.AddDays(90) };
        var listing = new Listing { ShopId = _shop.Id, Source = "test", ExternalId = "kettle", NotFoundSince = Start.AddDays(-5) };
        var others = Enumerable.Range(0, otherShops).Select(i => new Listing { ShopId = _shop.Id, Source = "test", ExternalId = $"other {i}" })
            .Append(new Listing { ShopId = _shop.Id, Source = "test", ExternalId = "also gone", NotFoundSince = Start.AddDays(-5) }).ToList();
        var alert = new Alert
        {
            OwnerId = owner.Id,
            Type = template.Type,
            WatchId = watch.Id,
            ListingId = listing.Id,
            Price = template.Price,
            IncludesDelivery = template.IncludesDelivery,
            CreatedAt = template.CreatedAt,
        };
        var destination = new NotificationDestination
        {
            OwnerId = owner.Id,
            Type = channel,
            Name = channel.ToString(),
            Settings = settings,
            IsDefault = true,
            Enabled = enabled,
            CreatedAt = Start,
        };
        var delivery = new NotificationDelivery { OwnerId = owner.Id, AlertId = alert.Id, DestinationId = destination.Id, Status = DeliveryStatus.Published };
        await SaveAsync([owner, watch, listing, .. others, alert, destination, delivery,
            .. others.Prepend(listing).Select(l => new WatchListing { OwnerId = owner.Id, WatchId = watch.Id, ListingId = l.Id, PackSize = 1 })]);
        return (watch, delivery.Id);
    }

    private async Task<NotificationDelivery> DeliveryStatusAsync(Guid id)
    {
        await using var connected = await database.ConnectAsync(Stop);
        return await connected.NotificationDeliveries.SingleAsync(d => d.Id == id, Stop);
    }

    private async Task SaveAsync(params object[] rows)
    {
        await using var connected = await database.ConnectAsync(Stop);
        connected.AddRange(rows);
        await connected.SaveChangesAsync(Stop);
    }

    private sealed class StoppedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeBox : ISecretBox
    {
        public Task<string> LockAsync(string secret, Guid ownerId, CancellationToken cancellationToken) => Task.FromResult($"locked:{secret}");

        public Task<string> OpenAsync(string locked, Guid ownerId, CancellationToken cancellationToken) => Task.FromResult(locked["locked:".Length..]);
    }

    private sealed class FakeDiscord : HttpMessageHandler
    {
        public HttpStatusCode Answer { get; set; } = HttpStatusCode.NoContent;
        public List<(string Address, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!.ToString(), await request.Content!.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(Answer);
        }
    }

    private sealed class FakeDirectory : IUserDirectory
    {
        public string? Address { get; set; } = "person@example.com";

        public Task<string?> VerifiedEmailAsync(string loginId, CancellationToken cancellationToken) =>
            Task.FromResult(loginId == "login-1" ? Address : null);
    }

    private sealed class FakeEmail : IEmailSender
    {
        public bool Works { get; set; } = true;
        public List<(string To, string Subject, string Text)> Sent { get; } = [];

        public Task SendAsync(string to, string subject, string text, CancellationToken cancellationToken)
        {
            if (!Works) throw new AmazonSimpleEmailServiceV2Exception("Down");
            Sent.Add((to, subject, text));
            return Task.CompletedTask;
        }
    }

    /// <summary>Never reaches AWS.</summary>
    private sealed class FakeCognito(string? verified) : AmazonCognitoIdentityProviderClient(new AnonymousAWSCredentials(), Amazon.RegionEndpoint.EUWest2)
    {
        public bool Missing { get; init; }
        public (string, string)? Asked { get; private set; }

        public override Task<AdminGetUserResponse> AdminGetUserAsync(AdminGetUserRequest request, CancellationToken cancellationToken = default)
        {
            Asked = (request.UserPoolId, request.Username);
            if (Missing) throw new UserNotFoundException("Gone");
            List<AttributeType> attributes = [new() { Name = "email", Value = "person@example.com" }];
            if (verified is not null) attributes.Add(new() { Name = "email_verified", Value = verified });
            return Task.FromResult(new AdminGetUserResponse { UserAttributes = attributes });
        }
    }

    /// <summary>Never reaches AWS.</summary>
    private sealed class FakeSes() : AmazonSimpleEmailServiceV2Client(new AnonymousAWSCredentials(), Amazon.RegionEndpoint.EUWest2)
    {
        public List<SendEmailRequest> Requests { get; } = [];

        public override Task<SendEmailResponse> SendEmailAsync(SendEmailRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(new SendEmailResponse());
        }
    }
}
