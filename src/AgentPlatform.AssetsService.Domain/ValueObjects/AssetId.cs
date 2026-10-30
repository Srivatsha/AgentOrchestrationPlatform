// File: AssetId.cs
// Strongly-typed identifier for an assets.Assets row. Kept local to this component rather than
// referencing a shared kernel - none exists yet, matching build-projects-service's ProjectId.cs
// and build-approvals-hitl's ApprovalTaskId.cs, both reasoned identically.

namespace AgentPlatform.AssetsService.Domain.ValueObjects;

/// <summary>
/// Immutable, equality-by-value identifier for an asset (<c>assets.Assets.AssetId</c>).
/// </summary>
public readonly record struct AssetId
{
    /// <summary>The underlying GUID value. Never <see cref="Guid.Empty"/> for a validly
    /// constructed instance.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates an <see cref="AssetId"/> wrapping the given GUID.
    /// </summary>
    /// <param name="value">The asset's GUID primary key. Must not be <see cref="Guid.Empty"/>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is
    /// <see cref="Guid.Empty"/>.</exception>
    public AssetId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("An asset identifier cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>
    /// Generates a brand-new, random <see cref="AssetId"/>. Used when inserting a new asset row -
    /// the database's own <c>DEFAULT NEWID()</c> is never relied upon, so the application layer
    /// always knows the new id synchronously, without a round-trip read-back.
    /// </summary>
    public static AssetId New() => new(Guid.NewGuid());

    /// <summary>Returns the canonical GUID string form of this identifier.</summary>
    public override string ToString() => Value.ToString();
}
