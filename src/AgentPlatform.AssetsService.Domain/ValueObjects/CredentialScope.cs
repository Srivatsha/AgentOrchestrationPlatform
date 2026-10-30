// File: CredentialScope.cs
// The (TargetType, ScopeName) pair identifying exactly what a run is checking out a credential
// for - field-for-field mirror of AgentPlatform.AgentRuntime.Domain.ValueObjects.CredentialScope.cs
// and, transitively, build-credential-broker's own CredentialScope shape (Domain cannot reference
// another component's assembly, so this is a local, independent type - the same "no shared kernel
// yet" gap every chunk integrating with the Broker has already documented in its own Domain
// project). This is the corrected, real two-part shape named in this chunk's brief and
// component-technical-specification.md §17's 2026-10-02 correction - never a single encoded
// string.

namespace AgentPlatform.AssetsService.Domain.ValueObjects;

/// <summary>
/// Identifies a credential scope: which kind of target system, and which named permission level
/// on it. Immutable, equality-by-value. Constructed from an asset's own stored
/// <c>(CredentialTargetType, CredentialScopeName)</c> pair - see <c>Asset.AsCredentialScope</c>.
/// </summary>
public sealed record CredentialScope
{
    /// <summary>The kind of external system this scope applies to (e.g. "server-tcp").</summary>
    public string TargetType { get; }

    /// <summary>The named permission level within that target type (e.g. "connect").</summary>
    public string ScopeName { get; }

    /// <summary>
    /// Creates a <see cref="CredentialScope"/> from its two required parts.
    /// </summary>
    /// <param name="targetType">Non-empty target system identifier.</param>
    /// <param name="scopeName">Non-empty scope name within that target type.</param>
    /// <exception cref="ArgumentException">Thrown when either argument is null, empty, or
    /// whitespace-only - fail-closed rather than letting a blank scope reach the Credential
    /// Broker, which would reject it anyway but only after a wasted network round trip.</exception>
    public CredentialScope(string targetType, string scopeName)
    {
        if (string.IsNullOrWhiteSpace(targetType))
        {
            throw new ArgumentException("TargetType must be provided.", nameof(targetType));
        }

        if (string.IsNullOrWhiteSpace(scopeName))
        {
            throw new ArgumentException("ScopeName must be provided.", nameof(scopeName));
        }

        TargetType = targetType;
        ScopeName = scopeName;
    }

    /// <summary>Renders as "TargetType/ScopeName", for logging.</summary>
    public override string ToString() => $"{TargetType}/{ScopeName}";
}
