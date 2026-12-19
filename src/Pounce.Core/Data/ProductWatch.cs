namespace Pounce.Core.Data;

/// <summary>A product one person is watching. Always filter on <see cref="OwnerId"/>.</summary>
public sealed class ProductWatch
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid OwnerId { get; init; }
    public required string Name { get; set; }

    /// <summary>In pounds, for one item including delivery.</summary>
    public required decimal TargetPrice { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }
    public required DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Null means it's still being watched. A stopped watch is hidden rather than deleted, so stopping can be undone.</summary>
    public DateTimeOffset? StoppedAt { get; set; }
}

/// <summary>A listing that belongs to a watch. Its key stops one person from watching the same listing twice.</summary>
public sealed class WatchListing
{
    public required Guid OwnerId { get; init; }
    public required Guid ListingId { get; init; }
    public required Guid WatchId { get; init; }

    /// <summary>How many items one purchase contains.</summary>
    public int PackSize { get; set; } = 1;
}

/// <summary>A saved request to add watches, so sending it twice doesn't add them twice.</summary>
public sealed class WatchRequest
{
    public required Guid OwnerId { get; init; }
    public required Guid RequestId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
}
