using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pounce.Core.Data;

namespace Pounce.Core.Sources;

/// <summary>The only way to read a price, so nothing can skip the checks made here.</summary>
public interface IPriceSources
{
    /// <summary>The keys of the sources that can be checked automatically.</summary>
    IReadOnlyCollection<string> Readable { get; }

    Task<PriceResult> GetPriceAsync(string source, ListingRef listing, CancellationToken cancellationToken);
}

public sealed class PriceSources : IPriceSources
{
    /// <summary>The rest of a source's monthly limit is kept for searches.</summary>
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
    }

    public IReadOnlyCollection<string> Readable { get; }

    public async Task<PriceResult> GetPriceAsync(string source, ListingRef listing, CancellationToken cancellationToken)
    {
        if (!_sources.TryGetValue(source, out var found)) return new PriceResult.Failed("This source isn't set up");
        if (found is not IPriceReader reader) return new PriceResult.Failed("This source can't be checked automatically");

        try
        {
            // If the count can't be read, this throws and the request isn't made.
            if (reader.MonthlyRequests is { } limit && !await ReserveAsync(source, limit * PercentForChecks / 100, cancellationToken))
            {
                _logger.LogWarning("{Source} has used its price checks for this month", source);
                return new PriceResult.RateLimited();
            }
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

    /// <summary>Counts a request before it's made. It's one statement, so requests at the same time can't pass the limit.</summary>
    private async Task<bool> ReserveAsync(string source, int most, CancellationToken cancellationToken)
    {
        var today = _clock.GetUtcNow();
        var month = new DateOnly(today.Year, today.Month, 1);
        await using var database = await _databases.ConnectAsync(cancellationToken);
        // EF Core doesn't retry SQL written by hand, and DSQL refuses writes that clash.
        return await database.Database.CreateExecutionStrategy().ExecuteAsync(token => database.Database.ExecuteSqlAsync($"""
            INSERT INTO pounce.source_usage AS u (source, month, requests)
            SELECT {source}, {month}, 1 WHERE {most} > 0
            ON CONFLICT (source, month) DO UPDATE SET requests = u.requests + 1 WHERE u.requests < {most}
            """, token), cancellationToken) == 1;
    }
}
