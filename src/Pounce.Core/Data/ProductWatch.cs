namespace Pounce.Core.Data;

/// <summary>A product one person is watching. Always filter on <see cref="OwnerId"/>.</summary>
public sealed class ProductWatch
{
    /// <summary>How long a new or renewed watch lasts.</summary>
    public static readonly TimeSpan Length = TimeSpan.FromDays(90);

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid OwnerId { get; init; }
    public required string Name { get; set; }

    /// <summary>In pounds, for one item including delivery.</summary>
    public required decimal TargetPrice { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }
    /// <summary>From then on it isn't checked, but it stays in the list so it can be renewed.</summary>
    public required DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Null means it's still being watched. A stopped watch is hidden, so stopping can be undone. <see cref="WatchCleanup"/> deletes it later.</summary>
    public DateTimeOffset? StoppedAt { get; set; }

    /// <summary>
    /// True means its alerts go to its <see cref="WatchDestination"/> rows, and with no rows they stay under the bell.
    /// Otherwise they go to the person's defaults. Null is from before this existed.
    /// </summary>
    public bool? OwnDestinations { get; set; }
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

/// <summary>
/// The time between a watch expiring and being renewed. Prices from then stay hidden, because they'd show that someone
/// else was still watching.
/// </summary>
public sealed class WatchPause
{
    public required Guid OwnerId { get; init; }
    public required Guid WatchId { get; init; }
    public required DateTimeOffset PausedAt { get; init; }
    public required DateTimeOffset ResumedAt { get; init; }
}

/// <summary>A saved request to add watches, so sending it twice doesn't add them twice.</summary>
public sealed class WatchRequest
{
    public required Guid OwnerId { get; init; }
    public required Guid RequestId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
}
