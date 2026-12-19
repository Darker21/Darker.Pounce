using Microsoft.Extensions.Logging;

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
    private readonly Dictionary<string, IPriceSource> _sources;
    private readonly ILogger<PriceSources> _logger;

    public PriceSources(IEnumerable<IPriceSource> sources, ILogger<PriceSources> logger)
    {
        // Fails at startup if two sources share a key, because prices could then come from the wrong one.
        _sources = sources.ToDictionary(source => source.Key, StringComparer.Ordinal);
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
}
