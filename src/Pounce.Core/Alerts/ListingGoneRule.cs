using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;

namespace Pounce.Core.Alerts;

public static class ListingGoneRule
{
    /// <summary>A broken source can make every listing look gone at once, so Owners hear about it no more than this often.</summary>
    public static readonly TimeSpan BrokenAlertsEvery = TimeSpan.FromDays(7);

    /// <summary>
    /// A week rather than a day, so listings that are only checked weekly by now still count. Each counts as its latest answer.
    /// </summary>
    private static readonly TimeSpan Recently = TimeSpan.FromDays(7);

    /// <summary>
    /// The alerts a "not found" answer causes: one for each person once it has been missing for three days since they
    /// started or renewed, or one for Owners instead if its source looks broken.
    /// </summary>
    /// <param name="listing">With this answer already applied but not saved, so the alerts are saved with it.</param>
    public static async Task<List<Alert>> ApplyAsync(PounceContext database, Listing listing, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (listing.NotFoundSince is not { } missingSince) return [];

        // This listing's own answer isn't saved yet, so it's counted here instead.
        var checkedRecently = database.Listings.Where(l => l.Source == listing.Source && l.Id != listing.Id && l.LastCheckedAt > now - Recently);
        var all = await checkedRecently.CountAsync(cancellationToken) + 1;
        var missing = await checkedRecently.CountAsync(l => l.NotFoundSince != null, cancellationToken) + 1;
        if (all >= 3 && missing * 2 > all)
        {
            var told = await database.Alerts.AnyAsync(a =>
                a.OwnerId == null && a.Type == AlertType.SourceBroken && a.Source == listing.Source && a.CreatedAt > now - BrokenAlertsEvery, cancellationToken);
            // People hear nothing, because their listings are probably still there. Once it's fixed, a later check tells them.
            return told ? [] : [new Alert { OwnerId = null, Type = AlertType.SourceBroken, Source = listing.Source, CreatedAt = now }];
        }

        var watches = await (
            from link in database.WatchListings
            where link.ListingId == listing.Id
            join watch in database.ProductWatches.Where(w => w.StoppedAt == null && w.ExpiresAt > now)
                on new { link.WatchId, link.OwnerId } equals new { WatchId = watch.Id, watch.OwnerId }
            select new
            {
                watch.Id,
                watch.OwnerId,
                // Counting from before they started or renewed would hint that someone else was already watching it.
                Since = database.WatchPauses.Where(p => p.OwnerId == watch.OwnerId && p.WatchId == watch.Id).Max(p => (DateTimeOffset?)p.ResumedAt) ?? watch.CreatedAt,
                Told = database.Alerts.Any(a => a.OwnerId == watch.OwnerId && a.WatchId == watch.Id && a.ListingId == listing.Id
                    && a.Type == AlertType.ListingGone && a.CreatedAt >= missingSince),
            }).ToListAsync(cancellationToken);

        return [.. watches
            .Where(watch => !watch.Told && now - (missingSince > watch.Since ? missingSince : watch.Since) >= Listing.MissesAllowed)
            .Select(watch => new Alert { OwnerId = watch.OwnerId, Type = AlertType.ListingGone, WatchId = watch.Id, ListingId = listing.Id, CreatedAt = now })];
    }

    /// <summary>How many of the product's other shops are still checked daily, as things stand now.</summary>
    public static Task<int> OtherShopsCheckedDailyAsync(PounceContext database, Alert alert, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var lostBefore = now - Listing.MissesAllowed;
        return database.WatchListings.CountAsync(link => link.OwnerId == alert.OwnerId && link.WatchId == alert.WatchId && link.ListingId != alert.ListingId
            && database.Listings.Any(l => l.Id == link.ListingId && l.Shop.Enabled && (l.NotFoundSince == null || l.NotFoundSince > lostBefore)), cancellationToken);
    }
}
