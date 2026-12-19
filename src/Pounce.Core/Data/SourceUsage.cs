namespace Pounce.Core.Data;

/// <summary>How many requests a source with a monthly limit has had. Each is counted before it's made.</summary>
public sealed class SourceUsage
{
    public required string Source { get; init; }

    /// <summary>The first day of the month, in UTC.</summary>
    public required DateOnly Month { get; init; }

    public int Requests { get; init; }
}
