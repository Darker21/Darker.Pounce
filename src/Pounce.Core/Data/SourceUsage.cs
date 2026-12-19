namespace Pounce.Core.Data;

/// <summary>How many requests a source has had in one billing period. Each is counted before it's made.</summary>
public sealed class SourceUsage
{
    public required string Source { get; init; }

    /// <summary>The day the billing period started, in UTC.</summary>
    public required DateOnly PeriodStart { get; init; }

    public int Requests { get; init; }
}
