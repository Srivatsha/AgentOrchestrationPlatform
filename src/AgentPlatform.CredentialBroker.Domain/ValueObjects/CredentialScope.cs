// File: CredentialScope.cs
// The (TargetType, ScopeName) pair that identifies exactly what a run is asking to check
// out - e.g. TargetType="Salesforce", ScopeName="read-only". Matches the primary key shape
// of registry.CredentialScopeDeclarations and the (TargetType, ScopeName) columns of
// security.CredentialAuditLog exactly, so no translation layer sits between this value
// object and either table.

namespace AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>
/// Identifies a credential scope: which kind of target system, and which named permission
/// level on it. Immutable, equality-by-value - two <see cref="CredentialScope"/> instances
/// with the same <see cref="TargetType"/> and <see cref="ScopeName"/> are the same scope.
/// </summary>
public sealed record CredentialScope
{
    /// <summary>The kind of external system this scope applies to (e.g. "Salesforce", "Snowflake").</summary>
    public string TargetType { get; }

    /// <summary>The named permission level within that target type (e.g. "read-only", "admin").</summary>
    public string ScopeName { get; }

    /// <summary>
    /// Creates a <see cref="CredentialScope"/> from its two required parts.
    /// </summary>
    /// <param name="targetType">Non-empty target system identifier.</param>
    /// <param name="scopeName">Non-empty scope name within that target type.</param>
    /// <exception cref="ArgumentException">Thrown when either argument is null, empty, or
    /// whitespace-only - an unnamed scope can never be authorized against
    /// <c>registry.CredentialScopeDeclarations</c>, so rejecting it here is the fail-closed
    /// choice rather than letting a blank scope silently reach the policy evaluator.</exception>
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

    /// <summary>Renders as "TargetType/ScopeName", for logging and audit reasons.</summary>
    public override string ToString() => $"{TargetType}/{ScopeName}";
}
