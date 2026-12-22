using System.Diagnostics;
using Amazon.Runtime;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Pounce.Core.Alerts;
using Pounce.Core.Data;
using Pounce.Tests.Data;

namespace Pounce.Tests.Alerts;

public sealed class PostgresAlertDispatchTests(PostgresTestDatabase database)
    : AlertDispatchTests(database), IClassFixture<PostgresTestDatabase>;

public sealed class DsqlAlertDispatchTests(DsqlTestDatabase database)
    : AlertDispatchTests(database), IClassFixture<DsqlTestDatabase>;

public abstract class AlertDispatchTests(TestDatabase database) : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2030, 1, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly FakePublisher _publisher = new();

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await database.EmptyAsync();

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Each_new_alert_is_published_once_to_each_default_destination()
    {
        var (owner, watch) = await WatchAsync();
        var email = await DestinationAsync(owner, ChannelType.Email);
        var discord = await DestinationAsync(owner, ChannelType.Discord);
        await DestinationAsync(owner, ChannelType.Discord, d => d.IsDefault = false);
        await DestinationAsync(owner, ChannelType.Email, d => d.Enabled = false);
        var alert = await AlertAsync(owner, watch);

        await RunAsync();
        await RunAsync();

        var deliveries = await DeliveriesAsync();
        Assert.Equal([email.Id, discord.Id], deliveries.Select(d => d.DestinationId).Order());
        Assert.All(deliveries, d => Assert.Equal((owner.Id, alert.Id, DeliveryStatus.Published), (d.OwnerId, d.AlertId, d.Status)));
        Assert.Equal(
            deliveries.Select(d => (d.Id, d.DestinationId == email.Id ? ChannelType.Email : ChannelType.Discord)).Order(),
            _publisher.Published.Order());
    }

    [Fact]
    public async Task Product_with_its_own_choices_uses_them_instead_of_the_defaults()
    {
        var owner = new User { LoginId = $"{Guid.NewGuid()}" };
        var (_, chosen) = await WatchAsync(owner, w => w.OwnDestinations = true);
        var (_, bellOnly) = await WatchAsync(owner, w => w.OwnDestinations = true);
        var (_, lost) = await WatchAsync(owner, w => w.OwnDestinations = true);
        var email = await DestinationAsync(owner, ChannelType.Email);
        var deals = await DestinationAsync(owner, ChannelType.Discord, d => d.IsDefault = false);
        var gone = await DestinationAsync(owner, ChannelType.Discord, d => d.Enabled = false);
        await SaveAsync(Choice(chosen, deals), Choice(chosen, gone), Choice(lost, gone));
        var toDeals = await AlertAsync(owner, chosen);
        await AlertAsync(owner, bellOnly);
        var toDefaults = await AlertAsync(owner, lost);

        await RunAsync();

        Assert.Equal(
            new[] { (toDeals.Id, deals.Id), (toDefaults.Id, email.Id) }.Order(),
            (await DeliveriesAsync()).Select(d => (d.AlertId, d.DestinationId)).Order());

        static WatchDestination Choice(ProductWatch watch, NotificationDestination destination) =>
            new() { OwnerId = watch.OwnerId, WatchId = watch.Id, DestinationId = destination.Id };
    }

    [Fact]
    public async Task Turning_a_destination_on_later_does_not_send_old_alerts()
    {
        var (owner, watch) = await WatchAsync();
        var email = await DestinationAsync(owner, ChannelType.Email, d => d.IsDefault = false);
        await AlertAsync(owner, watch);
        await RunAsync();
        await using (var connected = await database.ConnectAsync(Stop))
            await connected.NotificationDestinations.Where(d => d.Id == email.Id).ExecuteUpdateAsync(set => set.SetProperty(d => d.IsDefault, true), Stop);

        await RunAsync();
        Assert.Empty(await DeliveriesAsync());

        var next = await AlertAsync(owner, watch);
        await RunAsync();
        Assert.Equal(next.Id, Assert.Single(await DeliveriesAsync()).AlertId);
    }

    [Fact]
    public async Task Alert_sent_before_it_was_marked_as_routed_is_not_sent_again()
    {
        var (owner, watch) = await WatchAsync();
        var email = await DestinationAsync(owner, ChannelType.Email);
        var alert = await AlertAsync(owner, watch);
        await SaveAsync(new NotificationDelivery { OwnerId = owner.Id, AlertId = alert.Id, DestinationId = email.Id, Status = DeliveryStatus.Sent });

        await RunAsync();

        Assert.Single(await DeliveriesAsync());
        Assert.Empty(_publisher.Published);
    }

    [Fact]
    public async Task Failed_publish_is_tried_again_next_run()
    {
        var (owner, watch) = await WatchAsync();
        await DestinationAsync(owner, ChannelType.Email);
        await AlertAsync(owner, watch);
        _publisher.Works = false;

        await RunAsync();
        Assert.Equal(DeliveryStatus.Waiting, Assert.Single(await DeliveriesAsync()).Status);

        _publisher.Works = true;
        await RunAsync();
        Assert.Equal(DeliveryStatus.Published, Assert.Single(await DeliveriesAsync()).Status);
        Assert.Single(_publisher.Published);
    }

    [Fact]
    public async Task Nothing_goes_out_that_is_older_than_the_destination_stopped_someone_elses_or_for_every_owner()
    {
        var (owner, watch) = await WatchAsync();
        await DestinationAsync(owner, ChannelType.Email);
        await AlertAsync(owner, watch, Start.AddDays(-1));
        var (_, stopped) = await WatchAsync(owner, w => w.StoppedAt = Start);
        await AlertAsync(owner, stopped);
        var (other, theirs) = await WatchAsync();
        await AlertAsync(other, theirs);
        await SaveAsync(new Alert { OwnerId = null, Type = AlertType.SourceBroken, Source = "test", CreatedAt = Start.AddHours(1) });

        await RunAsync();

        Assert.Empty(await DeliveriesAsync());
        Assert.Empty(_publisher.Published);
    }

    [Fact]
    public async Task Sns_message_carries_only_the_delivery_its_channel_and_the_trace()
    {
        var sns = new RecordingSns();
        var delivery = Guid.NewGuid();
        using var source = new ActivitySource("test");
        using var listener = new ActivityListener { ShouldListenTo = _ => true, Sample = (ref _) => ActivitySamplingResult.AllData };
        ActivitySource.AddActivityListener(listener);
        using var trace = source.StartActivity("round");

        await new SnsAlertPublisher(sns, "arn:aws:sns:eu-west-2:000000000000:alerts").PublishAsync(delivery, ChannelType.Discord, Stop);

        var sent = Assert.Single(sns.Requests);
        Assert.Equal(("arn:aws:sns:eu-west-2:000000000000:alerts", delivery.ToString()), (sent.TopicArn, sent.Message));
        Assert.Equal("Discord", sent.MessageAttributes[SnsAlertPublisher.ChannelAttribute].StringValue);
        Assert.Equal(trace!.Id, sent.MessageAttributes[SnsAlertPublisher.TraceAttribute].StringValue);
        Assert.False(sent.MessageAttributes.ContainsKey(SnsAlertPublisher.TestAttribute));
    }

    [Fact]
    public async Task Test_carries_the_destination_and_says_it_is_a_test()
    {
        var sns = new RecordingSns();
        var destination = Guid.NewGuid();

        await new SnsAlertPublisher(sns, "arn:aws:sns:eu-west-2:000000000000:alerts").PublishTestAsync(destination, ChannelType.Email, Stop);

        var sent = Assert.Single(sns.Requests);
        Assert.Equal(destination.ToString(), sent.Message);
        Assert.Equal(("Email", "true"),
            (sent.MessageAttributes[SnsAlertPublisher.ChannelAttribute].StringValue, sent.MessageAttributes[SnsAlertPublisher.TestAttribute].StringValue));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("arn:aws:sns:eu-west-2:000000000000:alerts", true)]
    public void Publishing_is_only_set_up_where_there_is_a_topic(string? topic, bool expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Alerts:TopicArn"] = topic }).Build();

        var services = new ServiceCollection().AddAlertPublishing(configuration);

        Assert.Equal(expected, services.Any(s => s.ServiceType == typeof(IAlertDispatch)));
    }

    private Task RunAsync() => new AlertDispatch(_publisher, database, TimeProvider.System, NullLogger<AlertDispatch>.Instance).RunAsync(Stop);

    private Task<(User Owner, ProductWatch Watch)> WatchAsync() => WatchAsync(new User { LoginId = $"{Guid.NewGuid()}" }, _ => { });

    private async Task<(User Owner, ProductWatch Watch)> WatchAsync(User owner, Action<ProductWatch> change)
    {
        var watch = new ProductWatch { OwnerId = owner.Id, Name = "Kettle", TargetPrice = 20, CreatedAt = Start, ExpiresAt = Start.AddDays(90) };
        change(watch);
        await using var connected = await database.ConnectAsync(Stop);
        if (!await connected.Users.AnyAsync(u => u.Id == owner.Id, Stop)) connected.Add(owner);
        connected.Add(watch);
        await connected.SaveChangesAsync(Stop);
        return (owner, watch);
    }

    private async Task<NotificationDestination> DestinationAsync(User owner, ChannelType type, Action<NotificationDestination>? change = null)
    {
        var destination = new NotificationDestination { OwnerId = owner.Id, Type = type, Name = $"{type}", IsDefault = true, CreatedAt = Start };
        change?.Invoke(destination);
        await SaveAsync(destination);
        return destination;
    }

    private async Task<Alert> AlertAsync(User owner, ProductWatch watch, DateTimeOffset? when = null)
    {
        var alert = new Alert
        {
            OwnerId = owner.Id,
            Type = AlertType.ListingGone,
            WatchId = watch.Id,
            ListingId = Guid.NewGuid(),
            CreatedAt = when ?? Start.AddHours(1),
        };
        await SaveAsync(alert);
        return alert;
    }

    private async Task<List<NotificationDelivery>> DeliveriesAsync()
    {
        await using var connected = await database.ConnectAsync(Stop);
        return await connected.NotificationDeliveries.ToListAsync(Stop);
    }

    private async Task SaveAsync(params object[] rows)
    {
        await using var connected = await database.ConnectAsync(Stop);
        connected.AddRange(rows);
        await connected.SaveChangesAsync(Stop);
    }

    private sealed class FakePublisher : IAlertPublisher
    {
        public bool Works { get; set; } = true;
        public List<(Guid, ChannelType)> Published { get; } = [];

        public Task PublishAsync(Guid deliveryId, ChannelType channel, CancellationToken cancellationToken)
        {
            if (!Works) throw new AmazonSimpleNotificationServiceException("Down");
            Published.Add((deliveryId, channel));
            return Task.CompletedTask;
        }

        public Task PublishTestAsync(Guid destinationId, ChannelType channel, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>Never reaches AWS.</summary>
    private sealed class RecordingSns() : AmazonSimpleNotificationServiceClient(new AnonymousAWSCredentials(), Amazon.RegionEndpoint.EUWest2)
    {
        public List<PublishRequest> Requests { get; } = [];

        public override Task<PublishResponse> PublishAsync(PublishRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(new PublishResponse());
        }
    }
}
