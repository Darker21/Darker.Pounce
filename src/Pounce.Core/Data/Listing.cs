namespace Pounce.Core.Data;

/// <summary>One product at one shop. Everyone watching it shares it, so never show who else is.</summary>
public sealed class Listing
{
    /// <summary>Three days of misses. It's half a day less, because rounds don't start at exactly the same time each day.</summary>
    public static readonly TimeSpan MissesAllowed = TimeSpan.FromDays(2.5);

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid ShopId { get; init; }
    public Shop Shop { get; init; } = null!;

    /// <summary>The source that knows this listing. Kept here too, because its ID means nothing to another source.</summary>
    public required string Source { get; init; }

    /// <summary>The product's ID within its shop.</summary>
    public required string ExternalId { get; init; }

    public string? Barcode { get; set; }
    public string? PartNumber { get; set; }

    /// <summary>Null means it isn't checked.</summary>
    public DateTimeOffset? NextCheckAt { get; set; }

    /// <summary>When its source last gave a clear answer, so a failed check doesn't count.</summary>
    public DateTimeOffset? LastCheckedAt { get; set; }

    /// <summary>When its source last gave a price for it.</summary>
    public DateTimeOffset? LastFoundAt { get; set; }

    /// <summary>When its source first said it wasn't there. Blank again once it's found. A failed check doesn't change it.</summary>
    public DateTimeOffset? NotFoundSince { get; set; }

    /// <summary>When its source started giving errors instead of an answer. Blank again once it answers. Rate limits don't change it.</summary>
    public DateTimeOffset? FailingSince { get; set; }

    /// <summary>
    /// Set while a sudden drop waits to be checked again: when the check that saw it was due, so later checks keep to that time of day.
    /// </summary>
    public DateTimeOffset? DropDueAt { get; set; }
}
