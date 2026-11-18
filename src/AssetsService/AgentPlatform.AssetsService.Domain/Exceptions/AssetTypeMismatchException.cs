// File: AssetTypeMismatchException.cs
// Thrown by every typed Asset accessor (AsText/AsInteger/AsBool/AsJson/AsCredentialScope) when the
// stored AssetType does not match what was asked for - component-technical-specification.md §17's
// LSP note: "every typed getter ... throws the same AssetTypeMismatchException shape when the
// stored type doesn't match what was asked for - never a silent null or a type-specific exception
// per getter." One shape, naming both the stored and requested type, per this chunk's own
// Deliverables checklist.

namespace AgentPlatform.AssetsService.Domain.Exceptions;

using AgentPlatform.AssetsService.Domain.Enums;

/// <summary>Thrown when a typed getter is called against an asset stored as a different
/// <see cref="AssetType"/>. Never silently coerces or returns a default.</summary>
public sealed class AssetTypeMismatchException : Exception
{
    /// <summary>The asset name the mismatched call targeted.</summary>
    public string Name { get; }

    /// <summary>The type the asset is actually stored as.</summary>
    public AssetType StoredType { get; }

    /// <summary>The type the caller's getter requested.</summary>
    public AssetType RequestedType { get; }

    /// <summary>Creates the exception naming both the stored and requested type.</summary>
    /// <param name="name">The asset name the mismatched call targeted.</param>
    /// <param name="storedType">The type the asset is actually stored as.</param>
    /// <param name="requestedType">The type the caller's getter requested.</param>
    public AssetTypeMismatchException(string name, AssetType storedType, AssetType requestedType)
        : base($"Asset '{name}' is stored as '{storedType}' but was requested as '{requestedType}'.")
    {
        Name = name;
        StoredType = storedType;
        RequestedType = requestedType;
    }
}
