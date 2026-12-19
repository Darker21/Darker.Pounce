namespace Pounce.Core.Data;

public enum AlertType { TargetPrice }

/// <summary>Something one person should know. Always filter on <see cref="OwnerId"/>.</summary>
public sealed class Alert
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid OwnerId { get; init; }
    public required AlertType Type { get; init; }
    public required Guid WatchId { get; init; }
    public required Guid ListingId { get; init; }

    /// <summary>In pounds, for one item.</summary>
    public required decimal Price { get; init; }

    /// <summary>False when the delivery cost isn't known. Say so wherever the price is shown.</summary>
    public required bool IncludesDelivery { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Null means it's unread.</summary>
    public DateTimeOffset? ReadAt { get; set; }
}
