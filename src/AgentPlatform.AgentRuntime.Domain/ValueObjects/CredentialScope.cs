// File: CredentialScope.cs
// The (TargetType, ScopeName) pair identifying exactly what a session is checking out a
// credential for. Mirrors build-credential-broker's own CredentialScope shape field-for-field
// (Domain cannot reference another component's assembly, so this is a local, independent type -
// the same "no shared kernel yet" gap already recorded in that component's own Domain project).

namespace AgentPlatform.AgentRuntime.Domain.ValueObjects;

/// <summary>
/// Identifies a credential scope: which kind of target system, and which named permission
/// level on it. Immutable, equality-by-value.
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
