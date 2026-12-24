using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pounce.Core.Alerts;
using Pounce.Core.Data;

namespace Pounce.Core.Sources;

/// <summary>The only way to read a price or search a shop, so nothing can skip the checks made here.</summary>
public interface IPriceSources
{
    /// <summary>The keys of the sources that can be checked automatically.</summary>
    IReadOnlyCollection<string> Readable { get; }

    /// <summary>The keys of the sources that can look for products.</summary>
    IReadOnlyCollection<string> Searchable { get; }

    /// <summary>The sources that can cost money. Pausing stops these completely, including their free requests.</summary>
    IReadOnlyCollection<IPriceSource> Paid { get; }

    Task<PriceResult> GetPriceAsync(string source, ListingRef listing, CancellationToken cancellationToken);

    /// <returns>What it found, or what to tell the person if it couldn't look.</returns>
    Task<(IReadOnlyList<ListingCandidate> Found, string? Problem)> SearchAsync(
        string source, ProductQuery query, ShopRef shop, CancellationToken cancellationToken);

    /// <summary>The product's page at the shop, if its source is set up and knows it. Never makes a request.</summary>
    Uri? AddressOf(string source, ListingRef listing);
}

public sealed class PriceSources : IPriceSources
{
    /// <summary>Checks stop here, so the rest of a source's monthly limit is kept for searches.</summary>
    private const int PercentForChecks = 80;

    private readonly Dictionary<string, IPriceSource> _sources;
    private readonly IPounceDatabase _databases;
    private readonly TimeProvider _clock;
    private readonly ILogger<PriceSources> _logger;

    public PriceSources(IEnumerable<IPriceSource> sources, IPounceDatabase databases, TimeProvider clock, ILogger<PriceSources> logger)
    {
        // Fails at startup if two sources share a key, because prices could then come from the wrong one.
        _sources = sources.ToDictionary(source => source.Key, StringComparer.Ordinal);
        _databases = databases;
        _clock = clock;
        _logger = logger;
        Readable = [.. _sources.Values.OfType<IPriceReader>().Select(source => source.Key)];
        Searchable = [.. _sources.Values.OfType<IProductSearch>().Select(source => source.Key)];
        Paid = [.. _sources.Values.Where(source => source.CostPerRequest != 0)];
    }

    public IReadOnlyCollection<string> Readable { get; }
    public IReadOnlyCollection<string> Searchable { get; }
    public IReadOnlyCollection<IPriceSource> Paid { get; }

    public Uri? AddressOf(string source, ListingRef listing) => _sources.GetValueOrDefault(source)?.AddressOf(listing);

    public async Task<PriceResult> GetPriceAsync(string source, ListingRef listing, CancellationToken cancellationToken)
    {
        if (!_sources.TryGetValue(source, out var found)) return new PriceResult.Failed("This source isn't set up");
        if (found is not IPriceReader reader) return new PriceResult.Failed("This source can't be checked automatically");

        try
        {
            // If the count or the budget can't be read, this throws and the request isn't made.
            if (await ReserveAsync(reader, PercentForChecks, cancellationToken) != Reservation.Made) return new PriceResult.RateLimited();
            return await reader.GetPriceAsync(listing, cancellationToken);
        }
        catch (Exception problem) when (!cancellationToken.IsCancellationRequested)
        {
            // Only the type, because the message can include an address with a key in it.
            var type = problem.GetType().Name;
            _logger.LogWarning("Reading a price from {Source} failed: {Problem}", source, type);
            return new PriceResult.Failed(type);
        }
    }

    public async Task<(IReadOnlyList<ListingCandidate> Found, string? Problem)> SearchAsync(
        string source, ProductQuery query, ShopRef shop, CancellationToken cancellationToken)
    {
        if (!_sources.TryGetValue(source, out var found) || found is not IProductSearch search) return ([], "This shop can’t be searched");

        try
        {
            switch (await ReserveAsync(search, 100, cancellationToken))
            {
                case Reservation.Paused: return ([], "An Owner has paused searches for this shop");
                case Reservation.UsedUp: return ([], "Pounce has no searches left for this shop this month");
            }
            return (await search.SearchAsync(query, shop, cancellationToken), null);
        }
        catch (Exception problem) when (!cancellationToken.IsCancellationRequested)
        {
            // Only the type, because the message can include an address with a key in it.
            _logger.LogWarning("Searching {Source} failed: {Problem}", source, problem.GetType().Name);
            return ([], "This shop isn’t answering. Try again in a few minutes");
        }
    }

    private enum Reservation { Made, UsedUp, Paused }

    /// <summary>
    /// Counts a request and its cost before it's made. Both are saved together or not at all, and each is checked and
    /// changed in one statement, so requests at the same time can't pass either limit.
    /// </summary>
    private async Task<Reservation> ReserveAsync(IPriceSource source, int percent, CancellationToken cancellationToken)
    {
        if (source is { MonthlyRequests: null, CostPerRequest: 0 }) return Reservation.Made;

        var now = _clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var period = PeriodStart(today, source.BillingDay);
        // The budget covers sources with different billing days, so it keeps to calendar months.
        var month = new DateOnly(today.Year, today.Month, 1);
        var most = source.MonthlyRequests is { } limit ? limit * percent / 100 : int.MaxValue;
        await using var database = await _databases.ConnectAsync(cancellationToken);
        // DSQL refuses writes that clash, sometimes only at the end, so the whole transaction is tried again.
        return await database.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            // An alert from an attempt that failed would otherwise be saved twice.
            database.ChangeTracker.Clear();
            await using var transaction = await database.Database.BeginTransactionAsync(token);
            var budget = await Budget.ReadAsync(database, token);
            if (budget.Paused && source.CostPerRequest != 0)
            {
                _logger.LogInformation("{Source} wasn't asked, because paid checks are paused", source.Key);
                return Reservation.Paused;
            }
            var limitGbp = budget.LimitAt(now);
            // Returns nothing once the limit is reached.
            var made = await database.Database.SqlQuery<int>($"""
                INSERT INTO pounce.source_usage AS u (source, period_start, requests)
                SELECT {source.Key}, {period}, 1 WHERE {most} > 0
                ON CONFLICT (source, period_start) DO UPDATE SET requests = u.requests + 1 WHERE u.requests < {most}
                RETURNING u.requests AS "Value"
                """).ToListAsync(token);
            if (made.Count == 0)
            {
                _logger.LogWarning("{Source} has used its requests for this billing period", source.Key);
                return Reservation.UsedUp;
            }
            if (source.MonthlyRequests is { } all
                && await RequestsRule.ApplyAsync(database, source.Key, made[0], all * PercentForChecks / 100, all, period, now, token) is { } running)
            {
                database.Add(running);
            }
            if (source.CostPerRequest == 0 || made[0] <= source.FreeRequests)
            {
                await database.SaveChangesAsync(token);
                await transaction.CommitAsync(token);
                return Reservation.Made;
            }
            var spent = await database.Database.SqlQuery<decimal>($"""
                INSERT INTO pounce.budget_usage AS u (scope, month, spent_gbp)
                SELECT {BudgetUsage.Total}, {month}, {source.CostPerRequest} WHERE {source.CostPerRequest} <= {limitGbp}
                ON CONFLICT (scope, month) DO UPDATE SET spent_gbp = u.spent_gbp + {source.CostPerRequest}
                WHERE u.spent_gbp + {source.CostPerRequest} <= {limitGbp}
                RETURNING u.spent_gbp AS "Value"
                """).ToListAsync(token);
            if (spent.Count == 0)
            {
                _logger.LogWarning("{Source} wasn't asked, because this month's budget is used up", source.Key);
                // This undoes the count above, so the alert needs its own transaction.
                await transaction.RollbackAsync(token);
                database.ChangeTracker.Clear();
                await TellOwnersItIsUsedUpAsync(database, budget, month, source.CostPerRequest, now, token);
                return Reservation.UsedUp;
            }
            if (await BudgetRule.ApplyAsync(database, budget, spent[0], source.CostPerRequest, now, token) is { } alert) database.Add(alert);
            await database.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return Reservation.Made;
        }, cancellationToken);
    }

    private static async Task TellOwnersItIsUsedUpAsync(
        PounceContext database, Budget budget, DateOnly month, decimal cost, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var spent = await database.Database.SqlQuery<decimal>($"""
            SELECT spent_gbp AS "Value" FROM pounce.budget_usage WHERE scope = {BudgetUsage.Total} AND month = {month} FOR UPDATE
            """).ToListAsync(cancellationToken);
        // Nothing spent means the budget was set too low for even one request, which an Owner already knows.
        if (spent.Count == 0 || await BudgetRule.ApplyAsync(database, budget, spent[0], cost, now, cancellationToken) is not { } alert) return;
        database.Add(alert);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>When the billing period a day falls in started, and when the next one does.</summary>
    public static (DateOnly Start, DateOnly Next) Period(DateOnly today, int billingDay)
    {
        var start = PeriodStart(today, billingDay);
        var next = start.AddMonths(1);
        return (start, new DateOnly(next.Year, next.Month, Math.Min(billingDay, DateTime.DaysInMonth(next.Year, next.Month))));
    }

    internal static DateOnly PeriodStart(DateOnly today, int billingDay)
    {
        var start = InMonthOf(today);
        return start <= today ? start : InMonthOf(today.AddMonths(-1));

        DateOnly InMonthOf(DateOnly date) =>
            new(date.Year, date.Month, Math.Min(billingDay, DateTime.DaysInMonth(date.Year, date.Month)));
    }
}
