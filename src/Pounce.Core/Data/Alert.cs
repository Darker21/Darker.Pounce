namespace Pounce.Core.Data;

/// <summary>Only Owners get SourceBroken, ChecksFailing, and the ones about the budget and requests. ProductFailing is what an Owner passes on to the people affected.</summary>
public enum AlertType { TargetPrice, ListingGone, SourceBroken, ChecksFailing, ProductFailing, BudgetNearlyUsedUp, BudgetUsedUp, RequestsNearlyUsedUp, RequestsUsedUp }

/// <summary>Something one person should know. Always filter on <see cref="OwnerId"/>.</summary>
public sealed class Alert
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    /// <summary>Null means it's for every Owner, such as a source that looks broken. Only the API decides who that is.</summary>
    public required Guid? OwnerId { get; init; }

    public required AlertType Type { get; init; }

    /// <summary>Null for an Owner's alert, which isn't about anyone's watch.</summary>
    public Guid? WatchId { get; init; }

    public Guid? ListingId { get; init; }

    /// <summary>The source an Owner's alert is about. Null for the budget, which covers them all.</summary>
    public string? Source { get; init; }

    /// <summary>In pounds, for one item. Only price alerts have one.</summary>
    public decimal? Price { get; init; }

    /// <summary>False when the delivery cost isn't known. Say so wherever the price is shown.</summary>
    public bool IncludesDelivery { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// When it was decided where to send this. It's only decided once, so changing destinations later never sends old news.
    /// </summary>
    public DateTimeOffset? RoutedAt { get; set; }

    /// <summary>When an Owner passed a <see cref="AlertType.ChecksFailing"/> alert on to the people affected.</summary>
    public DateTimeOffset? ForwardedAt { get; set; }

    /// <summary>Null means it's unread.</summary>
    public DateTimeOffset? ReadAt { get; set; }
}
