using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;

namespace Pounce.Core.Alerts;

/// <summary>Tells Owners when a month's budget is nearly used up, and again when it is.</summary>
public static class BudgetRule
{
    private const decimal NearlyUsedUp = 0.8m;

    /// <summary>
    /// Call this in a transaction that has locked this month's usage, so requests at the same time can't both tell them.
    /// Each alert is sent once a month, and again if the limit has changed since.
    /// </summary>
    /// <param name="cost">What the request cost or would have cost. Less than this left means it's used up.</param>
    /// <returns>Null if there's nothing new to say.</returns>
    public static async Task<Alert?> ApplyAsync(
        PounceContext database, Budget budget, decimal spent, decimal cost, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // A higher limit is about to start, or to be undone. The next request after that looks again.
        if (now < budget.LimitStartsAt) return null;
        var limit = budget.LimitAt(now);
        var usedUp = spent + cost > limit;
        if (!usedUp && spent < limit * NearlyUsedUp) return null;

        var month = new DateTimeOffset(now.UtcDateTime.Year, now.UtcDateTime.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var changed = await database.BudgetChanges
            .Where(change => change.Scope == budget.Scope && change.OldLimitGbp != change.NewLimitGbp)
            .MaxAsync(change => (DateTimeOffset?)change.ChangedAt, cancellationToken);
        var since = changed > month ? changed.Value : month;
        var told = await database.Alerts.AnyAsync(a =>
            a.OwnerId == null && a.CreatedAt >= since
            && (a.Type == AlertType.BudgetUsedUp || (!usedUp && a.Type == AlertType.BudgetNearlyUsedUp)), cancellationToken);
        return told ? null : new Alert { OwnerId = null, Type = usedUp ? AlertType.BudgetUsedUp : AlertType.BudgetNearlyUsedUp, CreatedAt = now };
    }
}
