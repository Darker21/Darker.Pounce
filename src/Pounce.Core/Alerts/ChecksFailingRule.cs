using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;

namespace Pounce.Core.Alerts;

/// <summary>
/// Listings whose source gives errors instead of an answer. Owners hear first, without being told which products, because
/// that would show what other people watch. They can then pass it on to the people affected.
/// </summary>
public static class ChecksFailingRule
{
    public static readonly TimeSpan AlertsEvery = TimeSpan.FromDays(7);

    /// <param name="Told">Whether they've had an alert since it started failing.</param>
    public sealed record Affected(Guid OwnerId, Guid WatchId, Guid ListingId, DateTimeOffset From, bool Told);

    /// <summary>The alert for Owners a failed check causes, at most weekly for each source and once each time a listing starts failing.</summary>
    /// <param name="listing">With this failure already applied.</param>
    public static async Task<Alert?> ApplyAsync(PounceContext database, Listing listing, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (now - listing.FailingSince < Listing.MissesAllowed) return null;
        var affected = await AffectedAsync(database, database.Listings.Where(l => l.Id == listing.Id), now, cancellationToken);
        if (affected.Count == 0) return null;

        var due = affected.Min(a => a.From) + Listing.MissesAllowed;
        var since = due < now - AlertsEvery ? due : now - AlertsEvery;
        var told = await database.Alerts.AnyAsync(a =>
            a.OwnerId == null && a.Type == AlertType.ChecksFailing && a.Source == listing.Source && a.CreatedAt > since, cancellationToken);
        return told ? null : new Alert { OwnerId = null, Type = AlertType.ChecksFailing, Source = listing.Source, CreatedAt = now };
    }

    /// <summary>Whether another listing at this source has had a clear answer lately. If not, the source may be what's broken.</summary>
    public static Task<bool> IsSourceWorkingAsync(PounceContext database, string source, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var lately = now - PricePoint.Lasts;
        return database.Listings.AnyAsync(l => l.Source == source && l.FailingSince == null && l.LastCheckedAt > lately, cancellationToken);
    }

    /// <summary>Everyone whose product has been failing for three days since they started or renewed.</summary>
    public static Task<List<Affected>> AffectedAsync(PounceContext database, string source, DateTimeOffset now, CancellationToken cancellationToken) =>
        AffectedAsync(database, database.Listings.Where(l => l.Source == source && l.Shop.Enabled), now, cancellationToken);

    private static async Task<List<Affected>> AffectedAsync(
        PounceContext database, IQueryable<Listing> listings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var failing = await (
            from listing in listings
            where listing.FailingSince != null
            join link in database.WatchListings on listing.Id equals link.ListingId
            join watch in database.ProductWatches.Where(w => w.StoppedAt == null && w.ExpiresAt > now)
                on new { link.WatchId, link.OwnerId } equals new { WatchId = watch.Id, watch.OwnerId }
            select new
            {
                watch.OwnerId,
                WatchId = watch.Id,
                ListingId = listing.Id,
                FailingSince = listing.FailingSince!.Value,
                // Counting from before they started or renewed would hint that someone else was already watching it.
                Since = database.WatchPauses.Where(p => p.OwnerId == watch.OwnerId && p.WatchId == watch.Id).Max(p => (DateTimeOffset?)p.ResumedAt) ?? watch.CreatedAt,
                Told = database.Alerts.Any(a => a.OwnerId == watch.OwnerId && a.WatchId == watch.Id && a.ListingId == listing.Id
                    && a.Type == AlertType.ProductFailing && a.CreatedAt >= listing.FailingSince),
            }).ToListAsync(cancellationToken);

        return [.. failing
            .Select(f => new Affected(f.OwnerId, f.WatchId, f.ListingId, f.FailingSince > f.Since ? f.FailingSince : f.Since, f.Told))
            .Where(a => now - a.From >= Listing.MissesAllowed)];
    }
}
