using System.Diagnostics;
using System.Text.Json;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pounce.Core.Data;
using Pounce.Core.Telemetry;

namespace Pounce.Core.Alerts;

/// <summary>Hands one delivery to its channel. At home, this would call the channel directly.</summary>
public interface IAlertPublisher
{
    /// <summary>Throws if it wasn't accepted, so it can be tried again.</summary>
    Task PublishAsync(Guid deliveryId, ChannelType channel, CancellationToken cancellationToken);

    /// <summary>Asks the channel to send a test message to one destination. Throws if it wasn't accepted.</summary>
    Task PublishTestAsync(Guid destinationId, ChannelType channel, CancellationToken cancellationToken);
}

/// <summary>Sends only the delivery's ID. The channel looks up the rest, so nothing personal passes through SNS.</summary>
public sealed class SnsAlertPublisher(IAmazonSimpleNotificationService sns, string topicArn) : IAlertPublisher
{
    /// <summary>SNS starts each channel's Lambda by filtering on this.</summary>
    public const string ChannelAttribute = "channel";

    /// <summary>SNS doesn't pass traces on, so the channel continues the trace from this.</summary>
    public const string TraceAttribute = "traceparent";

    /// <summary>Set on a test, whose message is a destination's ID instead of a delivery's.</summary>
    public const string TestAttribute = "test";

    public Task PublishAsync(Guid deliveryId, ChannelType channel, CancellationToken cancellationToken) =>
        PublishAsync(deliveryId, channel, test: false, cancellationToken);

    public Task PublishTestAsync(Guid destinationId, ChannelType channel, CancellationToken cancellationToken) =>
        PublishAsync(destinationId, channel, test: true, cancellationToken);

    private async Task PublishAsync(Guid id, ChannelType channel, bool test, CancellationToken cancellationToken)
    {
        var request = new PublishRequest
        {
            TopicArn = topicArn,
            Message = id.ToString(),
            MessageAttributes = new() { [ChannelAttribute] = new MessageAttributeValue { DataType = "String", StringValue = channel.ToString() } },
        };
        if (Activity.Current?.Id is { } trace) request.MessageAttributes[TraceAttribute] = new MessageAttributeValue { DataType = "String", StringValue = trace };
        if (test) request.MessageAttributes[TestAttribute] = new MessageAttributeValue { DataType = "String", StringValue = "true" };
        await sns.PublishAsync(request, cancellationToken);
    }
}

/// <summary>What SNS hands a channel's Lambda.</summary>
public static class SnsDeliveries
{
    /// <returns>Each delivery's ID, or a test's destination ID, and the trace it was published in.</returns>
    public static List<(Guid Id, string? Trace, bool Test)> Read(JsonDocument snsEvent) =>
    [
        .. snsEvent.RootElement.GetProperty("Records").EnumerateArray().Select(record => record.GetProperty("Sns")).Select(sns => (
            Guid.Parse(sns.GetProperty("Message").GetString()!),
            Attribute(sns, SnsAlertPublisher.TraceAttribute),
            Attribute(sns, SnsAlertPublisher.TestAttribute) == "true")),
    ];

    private static string? Attribute(JsonElement sns, string name) =>
        sns.TryGetProperty("MessageAttributes", out var attributes) && attributes.TryGetProperty(name, out var value) ? value.GetProperty("Value").GetString() : null;
}

/// <summary>Runs after each round of checks.</summary>
public interface IAlertDispatch
{
    Task RunAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Saves a delivery for each new alert and each of its owner's default destinations, then publishes every delivery that
/// isn't published yet. One that fails waits for the next run.
/// </summary>
public sealed class AlertDispatch(IAlertPublisher publisher, IPounceDatabase databases, ILogger<AlertDispatch> logger) : IAlertDispatch
{
    /// <summary>The most one run adds or publishes. The rest wait for the next run.</summary>
    public const int MostPerRun = 100;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var run = PounceTelemetry.Source.StartActivity("publish alerts");
        await using var database = await databases.ConnectAsync(cancellationToken);
        await AddDeliveriesAsync(database, cancellationToken);

        var waiting = await (
            from delivery in database.NotificationDeliveries
            where delivery.Status == DeliveryStatus.Waiting
            join destination in database.NotificationDestinations.Where(d => d.Enabled)
                on new { delivery.DestinationId, delivery.OwnerId } equals new { DestinationId = destination.Id, destination.OwnerId }
            orderby delivery.Id
            select new { delivery.Id, destination.Type }).Take(MostPerRun).ToListAsync(cancellationToken);

        int published = 0, failed = 0;
        try
        {
            foreach (var delivery in waiting)
            {
                try
                {
                    await publisher.PublishAsync(delivery.Id, delivery.Type, cancellationToken);
                }
                catch (Exception problem) when (problem is not OperationCanceledException)
                {
                    // Only the type, because the message can include what AWS sent back.
                    logger.LogWarning("Publishing delivery {Delivery} failed, so it'll be tried next run: {Problem}", delivery.Id, problem.GetType().Name);
                    failed++;
                    continue;
                }
                // SNS has it now, so this must be saved even if time has run out.
                await database.NotificationDeliveries.Where(d => d.Id == delivery.Id && d.Status == DeliveryStatus.Waiting)
                    .ExecuteUpdateAsync(set => set.SetProperty(d => d.Status, DeliveryStatus.Published), CancellationToken.None);
                published++;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Ran out of time with {Waiting} deliveries left", waiting.Count - published - failed);
        }
        if (waiting.Count > 0) logger.LogInformation("Published {Published} deliveries. {Failed} failed", published, failed);
    }

    private async Task AddDeliveriesAsync(PounceContext database, CancellationToken cancellationToken)
    {
        // An Owner's alerts have no owner here, so they stay in the tray.
        var missing = await (
            from alert in database.Alerts
            from destination in database.NotificationDestinations
                .Where(d => d.OwnerId == alert.OwnerId && d.Enabled && d.IsDefault && d.CreatedAt <= alert.CreatedAt)
            where !database.NotificationDeliveries.Any(d => d.AlertId == alert.Id && d.DestinationId == destination.Id)
                // Stopping a product before its alert goes out stops the alert too.
                && (alert.WatchId == null || database.ProductWatches.Any(w => w.Id == alert.WatchId && w.OwnerId == alert.OwnerId && w.StoppedAt == null))
            orderby alert.CreatedAt
            select new NotificationDelivery { OwnerId = destination.OwnerId, AlertId = alert.Id, DestinationId = destination.Id })
            .Take(MostPerRun).ToListAsync(cancellationToken);
        if (missing.Count == 0) return;
        database.AddRange(missing);
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another run added the same ones first. Theirs will be published instead.
            database.ChangeTracker.Clear();
        }
    }
}

public static class AlertSetup
{
    /// <summary>Only where there's an SNS topic to publish to, so running the checker locally sends nothing.</summary>
    public static IServiceCollection AddAlertPublishing(this IServiceCollection services, IConfiguration configuration)
    {
        if (configuration["Alerts:TopicArn"] is not { Length: > 0 } topic) return services;
        return services
            .AddSingleton<IAmazonSimpleNotificationService>(_ => new AmazonSimpleNotificationServiceClient())
            .AddSingleton<IAlertPublisher>(provider => new SnsAlertPublisher(provider.GetRequiredService<IAmazonSimpleNotificationService>(), topic))
            .AddScoped<IAlertDispatch, AlertDispatch>();
    }
}
