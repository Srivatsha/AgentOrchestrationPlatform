// File: CredentialHostRules.cs
// The pure binding rule (owner decision 2026-11-20; Security Architect decisions D1 and D2 of build-destination-simplification). No I/O: the caller reads the revision's binding and passes it in.
//
// Rule, in order:
//   1. no destination                                            -> Refuse / HostInvalid
//   2. target type or scope name malformed                       -> Refuse / ScopeInvalid
//   3. no revision id                                            -> Refuse / ConnectionRequired   (a credential is never decided without the revision it is bound to)
//   4. revision unknown, archived, Superseded or Discarded       -> Refuse / RevisionNotUsable
//   5. the pair is not the revision's own credential pair        -> Refuse / ScopeInvalid
//   6. the revision's own destination cannot be normalised       -> Refuse / HostInvalid
//   7. destination is not the revision's own (name and port)     -> Refuse / DestinationMismatch
//   8. ACTIVE revision                                           -> Allow (approved by a second person: its own destination only)
//   9. DRAFT revision (D1): no open submission                   -> Refuse / NotSubmitted
//                           an Active revision of the tenant references the same (target type, scope) with a different destination
//                                                               -> Refuse / ScopeBoundElsewhere
//                           otherwise                            -> Allow (a fresh scope can be tested after submission, before its first approval)
// The fixed protections (metadata and link-local, loopback outside Development, the platform's own endpoints) are NOT part of this rule: every engine applies
// FixedDestinationProtections itself, at the socket, because it is the engine that knows the resolved address.

namespace AgentPlatform.CredentialHosts.Domain;

/// <summary>Pure rules: scope shape and the binding decision.</summary>
public static class CredentialHostRules
{
    /// <summary>The longest scope name (the Credential Broker's vault path segment limit; equals CredentialScopeNameRule.MaxLength).</summary>
    public const int MaxScopeNameLength = 40;

    /// <summary>The longest target type (the Broker's limit).</summary>
    public const int MaxTargetTypeLength = 50;

    /// <summary>True when the scope name has the shape the Credential Broker accepts: 1 to 40 ASCII letters, digits or hyphens, starting and ending with a letter or digit.</summary>
    /// <param name="scopeName">The scope name as entered (not lower-cased).</param>
    /// <returns>True when well-formed. This is a deliberate copy of AgentCatalog.Domain.Rules.CredentialScopeNameRule (Domain references nothing); a parity test keeps them equal.</returns>
    public static bool IsValidScopeName(string? scopeName)
    {
        if (string.IsNullOrEmpty(scopeName) || scopeName.Length > MaxScopeNameLength)
        {
            return false;
        }

        foreach (var c in scopeName)
        {
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-'))
            {
                return false;
            }
        }

        return scopeName[0] != '-' && scopeName[^1] != '-';
    }

    /// <summary>True when the target type is non-empty, at most 50 characters and made of letters, digits, hyphen or underscore.</summary>
    /// <param name="targetType">The target type.</param>
    /// <returns>True when well-formed.</returns>
    public static bool IsValidTargetType(string? targetType) =>
        !string.IsNullOrEmpty(targetType) && targetType.Length <= MaxTargetTypeLength && targetType.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>The binding rule.</summary>
    /// <param name="query">The question.</param>
    /// <param name="binding">What the server read about the query's revision; null when the revision is unknown to the tenant.</param>
    /// <returns>The decision.</returns>
    /// <remarks>Steps: see the file header, rows 1 to 9, in order.</remarks>
    public static CredentialHostDecision Decide(CredentialHostQuery query, RevisionBinding? binding)
    {
        if (query.Host is null)
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.HostInvalid);
        }

        if (!IsValidScopeName(query.ScopeName) || !IsValidTargetType(query.TargetType))
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.ScopeInvalid);
        }

        if (query.RevisionId is null)
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.ConnectionRequired);
        }

        if (binding is null)
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.RevisionNotUsable);
        }

        var isDraft = string.Equals(binding.Status, "Draft", StringComparison.Ordinal);
        if (!isDraft && !string.Equals(binding.Status, "Active", StringComparison.Ordinal))
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.RevisionNotUsable);
        }

        if (!string.Equals(binding.TargetType, query.TargetType, StringComparison.Ordinal)
            || !string.Equals(binding.ScopeName, query.ScopeName, StringComparison.OrdinalIgnoreCase))
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.ScopeInvalid);
        }

        if (binding.Destination is null)
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.HostInvalid);
        }

        if (!binding.Destination.SameDestination(query.Host))
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.DestinationMismatch);
        }

        if (!isDraft)
        {
            return CredentialHostDecision.Allowed;
        }

        if (!binding.HasOpenSubmission)
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.NotSubmitted);
        }

        return binding.OtherActiveDestinations.Any(other => !binding.Destination.SameDestination(other))
            ? CredentialHostDecision.Refuse(CredentialHostRefusal.ScopeBoundElsewhere)
            : CredentialHostDecision.Allowed;
    }
}
