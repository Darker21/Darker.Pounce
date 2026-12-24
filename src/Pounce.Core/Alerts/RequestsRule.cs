using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;

namespace Pounce.Core.Alerts;

/// <summary>Tells Owners when a source has too few requests left for daily checks, and again when it has none.</summary>
public static class RequestsRule
{
    /// <summary>
    /// Call this in the transaction that counted the request, so requests at the same time can't both tell them.
    /// Each alert is sent once in a billing period.
    /// </summary>
    /// <param name="used">Includes the request just counted.</param>
    /// <param name="forChecks">How many can be used before daily checks stop.</param>
    /// <returns>Null if there's nothing new to say.</returns>
    public static async Task<Alert?> ApplyAsync(
        PounceContext database, string source, int used, int forChecks, int most, DateOnly period, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (used < forChecks) return null;
        var usedUp = used >= most;
        var since = new DateTimeOffset(period.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var told = await database.Alerts.AnyAsync(a =>
            a.OwnerId == null && a.Source == source && a.CreatedAt >= since
            && (a.Type == AlertType.RequestsUsedUp || (!usedUp && a.Type == AlertType.RequestsNearlyUsedUp)), cancellationToken);
        return told ? null : new Alert
        {
            OwnerId = null,
            Type = usedUp ? AlertType.RequestsUsedUp : AlertType.RequestsNearlyUsedUp,
            Source = source,
            CreatedAt = now,
        };
    }
}
