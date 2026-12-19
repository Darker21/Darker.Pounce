namespace Pounce.Core.Data;

/// <summary>Someone who uses Pounce. Added the first time they save something.</summary>
public sealed class User
{
    /// <summary>Pounce's own ID for them, which everything they own is stored under.</summary>
    public Guid Id { get; init; } = Guid.CreateVersion7();

    /// <summary>The login provider's ID for them.</summary>
    public required string LoginId { get; init; }
}
