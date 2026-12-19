using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;
using Pounce.Core.Prices;

namespace Pounce.Core.Alerts;

public static class TargetPriceRule
{
    /// <summary>
    /// The alerts a new price causes, one for each person whose target it reaches. After that it stays quiet until the
    /// product goes above their target and drops back, or gets cheaper still.
    /// </summary>
    /// <param name="found">Not saved yet, so it can be saved together with its alerts.</param>
    public static async Task<List<Alert>> ApplyAsync(PounceContext database, PricePoint found, CancellationToken cancellationToken)
    {
        if (found.InStock == false) return [];
        var now = found.CheckedAt;
        var watches = await (
            from link in database.WatchListings
            where link.ListingId == found.ListingId
            join watch in database.ProductWatches.Where(w => w.StoppedAt == null && w.ExpiresAt > now)
                on new { link.WatchId, link.OwnerId } equals new { WatchId = watch.Id, watch.OwnerId }
            select new
            {
                watch.Id,
                watch.OwnerId,
                watch.TargetPrice,
                link.PackSize,
                // Anything from before they started or renewed is ignored, because it could come from someone else's watch.
                Since = database.WatchPauses.Where(p => p.OwnerId == watch.OwnerId && p.WatchId == watch.Id).Max(p => (DateTimeOffset?)p.ResumedAt) ?? watch.CreatedAt,
            }).ToListAsync(cancellationToken);

        var alerts = new List<Alert>();
        foreach (var watch in watches)
        {
            var price = ItemPrice.Of(found, watch.PackSize);
            if (price.Amount > watch.TargetPrice) continue;

            var last = await database.Alerts.AsNoTracking()
                .Where(a => a.OwnerId == watch.OwnerId && a.WatchId == watch.Id && a.Type == AlertType.TargetPrice && a.CreatedAt >= watch.Since)
                .OrderByDescending(a => a.CreatedAt).FirstOrDefaultAsync(cancellationToken);
            if (last is not null && price.Amount >= last.Price)
            {
                var before = await database.WatchListings.Where(link => link.OwnerId == watch.OwnerId && link.WatchId == watch.Id)
                    .Select(link => new
                    {
                        link.ListingId,
                        link.PackSize,
                        Price = database.PricePoints.Where(p => p.ListingId == link.ListingId && p.CheckedAt >= watch.Since && p.CheckedAt < now)
                            .OrderByDescending(p => p.CheckedAt).FirstOrDefault(),
                    }).ToListAsync(cancellationToken);
                // An old price at another shop says nothing about today. An old one here means checks were missed, not that it rose.
                var alreadyLow = before.Any(shop => shop.Price is { InStock: not false } earlier
                    && (shop.ListingId == found.ListingId || now - earlier.CheckedAt < PricePoint.Lasts)
                    && ItemPrice.Of(earlier, shop.PackSize).Amount <= watch.TargetPrice);
                if (alreadyLow) continue;
            }
            alerts.Add(new Alert
            {
                OwnerId = watch.OwnerId,
                Type = AlertType.TargetPrice,
                WatchId = watch.Id,
                ListingId = found.ListingId,
                Price = price.Amount,
                IncludesDelivery = price.IncludesDelivery,
                CreatedAt = now,
            });
        }
        return alerts;
    }
}
