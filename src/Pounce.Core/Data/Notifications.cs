namespace Pounce.Core.Data;

/// <summary>Stored as a word, and sent with each message so SNS can start the right channel.</summary>
public enum ChannelType { Email, Discord }

/// <summary>Somewhere one person's alerts are sent. Always filter on <see cref="OwnerId"/>.</summary>
public sealed class NotificationDestination
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid OwnerId { get; init; }
    public required ChannelType Type { get; init; }
    public required string Name { get; set; }

    /// <summary>Encrypted. Email needs none, because it goes to their Cognito address.</summary>
    public string? Settings { get; set; }

    /// <summary>Used for every watch that hasn't chosen its own destinations.</summary>
    public bool IsDefault { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Set when Discord is disconnected, which turns it off. For 60 seconds it can be undone. After that its webhook is
    /// deleted on Discord's side and <see cref="Settings"/> is cleared.
    /// </summary>
    public DateTimeOffset? DisconnectedAt { get; set; }

    /// <summary>When a test was last sent here, so people can send at most one a minute.</summary>
    public DateTimeOffset? TestedAt { get; set; }

    /// <summary>Alerts from before this are never sent here, so adding a destination doesn't send old news.</summary>
    public required DateTimeOffset CreatedAt { get; init; }
}

public enum DeliveryStatus { Waiting, Published, Sent, Failed }

/// <summary>
/// One alert going to one destination. It's saved before it's published, so a failed publish is tried again, and its
/// channel can see if SNS delivers it twice.
/// </summary>
public sealed class NotificationDelivery
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid OwnerId { get; init; }
    public required Guid AlertId { get; init; }
    public required Guid DestinationId { get; init; }
    public DeliveryStatus Status { get; set; }

    /// <summary>How many times its channel has tried to send it.</summary>
    public int Attempts { get; set; }

    public DateTimeOffset? SentAt { get; set; }
}
