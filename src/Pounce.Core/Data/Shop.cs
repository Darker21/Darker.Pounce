namespace Pounce.Core.Data;

/// <summary>Where you would buy something, such as Currys.</summary>
public sealed class Shop
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string Name { get; set; }

    /// <summary>The key of the source that supplies its prices.</summary>
    public required string Source { get; set; }

    /// <summary>The shop's ID within that source.</summary>
    public required string ExternalId { get; set; }

    /// <summary>A shop that isn't enabled is skipped everywhere.</summary>
    public bool Enabled { get; set; } = true;
}
