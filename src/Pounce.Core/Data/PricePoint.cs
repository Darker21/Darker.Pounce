using Pounce.Core.Sources;

namespace Pounce.Core.Data;

/// <summary>What a listing cost at one moment.</summary>
public sealed class PricePoint
{
    /// <summary>How long a price counts as current. A day and a half, so a check that's a little late isn't a problem but a missed one is.</summary>
    public static readonly TimeSpan Lasts = TimeSpan.FromDays(1.5);

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid ListingId { get; init; }
    public required DateTimeOffset CheckedAt { get; init; }
    public required decimal Price { get; init; }
    public required string Currency { get; init; }

    /// <summary>Null means unknown, which isn't the same as free.</summary>
    public decimal? Delivery { get; init; }

    /// <summary>Null means unknown.</summary>
    public bool? InStock { get; init; }

    public required Condition Condition { get; init; }
    public string? Seller { get; init; }
}
