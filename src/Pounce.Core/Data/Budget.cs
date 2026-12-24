using Microsoft.EntityFrameworkCore;

namespace Pounce.Core.Data;

/// <summary>The most paid requests can cost in a calendar month, and whether an Owner has paused them.</summary>
public sealed class Budget
{
    /// <summary>Used until an Owner first changes something, because there's no row before then.</summary>
    public const decimal StartingLimitGbp = 10;

    /// <summary>How long a higher limit waits, so it can be undone before any of the extra is spent.</summary>
    public static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(60);

    public required string Scope { get; init; }
    public decimal LimitGbp { get; private set; } = StartingLimitGbp;

    /// <summary>The limit that applies until <see cref="LimitStartsAt"/>. Null once a limit applies at once.</summary>
    public decimal? PreviousLimitGbp { get; private set; }

    public DateTimeOffset? LimitStartsAt { get; private set; }
    public bool Paused { get; set; }

    public decimal LimitAt(DateTimeOffset now) => now < LimitStartsAt ? PreviousLimitGbp!.Value : LimitGbp;

    /// <summary>A lower limit applies at once. A higher one waits.</summary>
    public void SetLimit(decimal limit, DateTimeOffset now)
    {
        var current = LimitAt(now);
        LimitGbp = limit;
        (PreviousLimitGbp, LimitStartsAt) = limit > current ? (current, now + UndoTime) : ((decimal?)null, (DateTimeOffset?)null);
    }

    public static async Task<Budget> ReadAsync(PounceContext database, CancellationToken cancellationToken) =>
        await database.Budgets.AsNoTracking().SingleOrDefaultAsync(budget => budget.Scope == BudgetUsage.Total, cancellationToken)
        ?? new Budget { Scope = BudgetUsage.Total };
}

/// <summary>One change to a budget. They're kept for good, and the newest can be undone for a minute.</summary>
public sealed class BudgetChange
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string Scope { get; init; }

    /// <summary>The Owner who made it.</summary>
    public required Guid ChangedBy { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }
    public required decimal OldLimitGbp { get; init; }
    public required decimal NewLimitGbp { get; init; }
    public required bool WasPaused { get; init; }
    public required bool IsPaused { get; init; }

    /// <summary>The change this one put back, if it's an undo.</summary>
    public Guid? UndoOf { get; init; }
}
