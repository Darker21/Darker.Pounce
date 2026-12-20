using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pounce.Core.Alerts;
using Pounce.Core.Data;
using Pounce.Core.Sources;
using Pounce.Core.Telemetry;

namespace Pounce.Core.Checks;

/// <summary>One scheduled round of price checks. Whatever runs the timer calls this.</summary>
public interface IPriceCheckJob
{
    Task RunAsync(CancellationToken cancellationToken);
}

public sealed class PriceCheckJob(
    IPriceSources sources, IPounceDatabase databases, TimeProvider clock, ILogger<PriceCheckJob> logger) : IPriceCheckJob
{
    /// <summary>The most one round checks. The rest wait for the next round.</summary>
    public const int MostPerRound = 200;

    private static readonly TimeSpan Daily = TimeSpan.FromDays(1);
    private static readonly TimeSpan Weekly = TimeSpan.FromDays(7);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var round = PounceTelemetry.Source.StartActivity("price check round", ActivityKind.Consumer);
        // Check this before connecting, so a round with nothing to do doesn't need a database.
        if (sources.Readable.Count == 0)
        {
            logger.LogInformation("No price sources are set up, so nothing was checked");
            return;
        }

        await using var database = await databases.ConnectAsync(cancellationToken);
        var started = clock.GetUtcNow();
        var due = await database.Listings
            .Include(listing => listing.Shop)
            .Where(listing => listing.NextCheckAt <= started && listing.Shop.Enabled && sources.Readable.Contains(listing.Source))
            // Checks can cost money, so don't make any that nobody is waiting for.
            .Where(listing => database.WatchListings.Any(link =>
                link.ListingId == listing.Id && database.ProductWatches.Any(watch => watch.Id == link.WatchId && watch.StoppedAt == null && watch.ExpiresAt > started)))
            .OrderBy(listing => listing.NextCheckAt)
            .Take(MostPerRound)
            .ToListAsync(cancellationToken);

        int found = 0, missed = 0, waiting = due.Count;
        try
        {
            foreach (var listing in due)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await ClaimAsync(database, listing, cancellationToken))
                {
                    if (await CheckAsync(database, listing, cancellationToken)) found++;
                    else missed++;
                }
                waiting--;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Ran out of time with {Waiting} listings left", waiting);
        }
        logger.LogInformation("Found {Found} prices. {Missed} checks found none", found, missed);
    }

    /// <summary>
    /// Moves the next check on before asking for a price, so two rounds at once can't both pay for it.
    /// A check that then fails waits for its next turn, because trying again could cost money.
    /// </summary>
    private async Task<bool> ClaimAsync(PounceContext database, Listing listing, CancellationToken cancellationToken)
    {
        var due = listing.NextCheckAt!.Value;
        var next = NextCheck(due, clock.GetUtcNow(), TimeBetweenChecks(listing));
        return await database.Listings
            .Where(l => l.Id == listing.Id && l.NextCheckAt == due)
            .ExecuteUpdateAsync(set => set.SetProperty(l => l.NextCheckAt, next), cancellationToken) == 1;
    }

    /// <summary>Keeps to the same time of day however late a round runs, and skips any days that were missed.</summary>
    internal static DateTimeOffset NextCheck(DateTimeOffset due, DateTimeOffset now, TimeSpan between) =>
        due + Daily * Math.Floor((now - due) / Daily) + between;

    /// <summary>
    /// A listing that has been missing for a while is checked less often rather than never. If it comes back, or its
    /// source was broken, its price returns without anyone having to do anything.
    /// </summary>
    private TimeSpan TimeBetweenChecks(Listing listing) =>
        clock.GetUtcNow() - listing.NotFoundSince >= Listing.MissesAllowed ? Weekly : Daily;

    private async Task<bool> CheckAsync(PounceContext database, Listing listing, CancellationToken cancellationToken)
    {
        var due = listing.NextCheckAt!.Value;
        var before = TimeBetweenChecks(listing);
        var result = await sources.GetPriceAsync(
            listing.Source, new ListingRef(new ShopRef(listing.Shop.ExternalId), listing.ExternalId), cancellationToken);
        var now = clock.GetUtcNow();
        // Rate limits and failures say nothing about the listing, so they change nothing here.
        if (result is PriceResult.Found or PriceResult.NotFound) listing.LastCheckedAt = now;
        if (result is PriceResult.NotFound)
        {
            listing.NotFoundSince ??= now;
            var alerts = await ListingGoneRule.ApplyAsync(database, listing, now, CancellationToken.None);
            database.AddRange(alerts);
            if (alerts.Count > 0) logger.LogInformation("Saved {Alerts} alerts that listing {Listing} has gone", alerts.Count, listing.Id);
        }
        if (result is PriceResult.Found price)
        {
            listing.LastFoundAt = now;
            listing.NotFoundSince = null;
            var point = new PricePoint
            {
                ListingId = listing.Id,
                CheckedAt = now,
                Price = price.Price,
                Currency = price.Currency,
                Delivery = price.Delivery,
                InStock = price.InStock,
                Condition = price.Condition,
                Seller = price.Seller,
            };
            // Saved together, so a price can't be kept without its alert. Both matter more than the time running out.
            var alerts = await TargetPriceRule.ApplyAsync(database, point, CancellationToken.None);
            database.Add(point);
            database.AddRange(alerts);
            if (alerts.Count > 0) logger.LogInformation("Saved {Alerts} alerts for listing {Listing}", alerts.Count, listing.Id);
        }

        var between = TimeBetweenChecks(listing);
        if (between != before)
        {
            listing.NextCheckAt = NextCheck(due, now, between);
            logger.LogInformation("Listing {Listing} will now be checked every {Days} days", listing.Id, between.Days);
        }

        try
        {
            // The price may have been paid for, so save it even if time has run out.
            await database.SaveChangesAsync(CancellationToken.None);
            return result is PriceResult.Found;
        }
        catch (DbUpdateException problem)
        {
            // Only the type, because the message can include what the source sent. One bad price mustn't stop the round.
            logger.LogError("Saving a price for listing {Listing} failed: {Problem}", listing.Id, problem.GetBaseException().GetType().Name);
            database.ChangeTracker.Clear();
            return false;
        }
    }
}
