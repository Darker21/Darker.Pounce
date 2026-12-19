namespace Pounce.Core.Data;

/// <summary>What a month's paid requests have cost. Each is added before it's made, so one that fails still counts.</summary>
public sealed class BudgetUsage
{
    /// <summary>The scope that covers every source together.</summary>
    public const string Total = "total";

    public required string Scope { get; init; }

    /// <summary>The first day of the month, in UTC.</summary>
    public required DateOnly Month { get; init; }

    public decimal SpentGbp { get; init; }
}
