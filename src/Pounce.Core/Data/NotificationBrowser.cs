namespace Pounce.Core.Data;

/// <summary>One browser a person has added for notifications. Always filter on <see cref="OwnerId"/>.</summary>
public sealed class NotificationBrowser
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid OwnerId { get; init; }
    public required string Name { get; init; }

    /// <summary>Its <see cref="Alerts.PushAddress"/>, encrypted. Never log or return it.</summary>
    public required string Settings { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Set when it's removed. For 60 seconds that can be undone, then <see cref="WatchCleanup"/> deletes it.</summary>
    public DateTimeOffset? RemovedAt { get; set; }
}
