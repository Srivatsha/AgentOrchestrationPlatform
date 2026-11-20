// File: CredentialHostRules.cs
// The pure decision table of "allowed hosts per credential scope" (threat model connection-wizard.md section 5.2; controls W2 and W3). No I/O: the caller
// reads the scope's list and passes it in (null = the scope is UNBOUND, i.e. no list was ever approved).
//
// Decision table, in order:
//   1. target type or scope name malformed                                 -> Refuse / ScopeInvalid
//   2. scope BOUND (list is not null): an Active entry matches host + port -> Allow (matched entry id)
//                                       otherwise (including an empty list) -> Refuse / HostNotListed       (removing entries never unbinds)
//   3. scope UNBOUND and the revision is a Draft                            -> Refuse / NoListDraft          (a Draft never gets a credential for an unbound scope)
//   4. scope UNBOUND, Active, purpose BrowserSecureText, SampleRequest or
//      TestRequest                                                          -> Refuse / NoListNotPermitted   (new capabilities: nothing to stay compatible with; WA-F02. The test then runs
//                                                                                                             unauthenticated and reports NoAllowedHosts)
//   4b. scope UNBOUND, target type Relational, ANY purpose (test, discover, run call), Draft or Active
//                                                                           -> Refuse / NoListNotPermitted   (WB-F02: relational logins are new in this chunk, so there is no legacy behaviour
//                                                                                                             to keep; an Admin pair must list the server before any SQL login leaves the vault)
//   5. scope UNBOUND, Active, any other purpose (reachability, run call) of any other target type -> NoListLegacyAllow (today's behaviour, audited as such)
// Matching is ordinal on normalised text: exact name and exact port, or a one-label wildcard (*.suffix matches "label.suffix" only: not the suffix itself, not a deeper
// name, not "evil" + suffix, not "suffix.evil.net"). An IP literal matches only an identical literal entry, never a name and never a wildcard.

namespace AgentPlatform.CredentialHosts.Domain;

/// <summary>Pure rules: scope shape, host matching and the decision table.</summary>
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

    /// <summary>True when the host matches the pattern (exact, or one-label wildcard) on name and port.</summary>
    /// <param name="pattern">A normalised list entry.</param>
    /// <param name="host">A normalised destination.</param>
    /// <returns>True on a match.</returns>
    /// <remarks>
    /// Steps: the port must be equal. An exact pattern needs an ordinal-equal name (IP literal and name never cross-match because both are normalised text).
    /// A wildcard never matches an IP literal; it matches when the host ends with "." + suffix and the text before that is exactly one non-empty label (no dot).
    /// </remarks>
    public static bool Matches(CredentialHostPattern pattern, CredentialHost host)
    {
        if (pattern.Port != host.Port)
        {
            return false;
        }

        if (!pattern.IsWildcard)
        {
            return string.Equals(pattern.Name, host.Name, StringComparison.Ordinal);
        }

        if (host.IsIpLiteral)
        {
            return false;
        }

        var suffix = pattern.Name[1..]; // ".example.com"
        if (!host.Name.EndsWith(suffix, StringComparison.Ordinal) || host.Name.Length <= suffix.Length)
        {
            return false;
        }

        var label = host.Name[..^suffix.Length];
        return label.Length > 0 && !label.Contains('.');
    }

    /// <summary>The decision table.</summary>
    /// <param name="query">The question.</param>
    /// <param name="list">The scope's Active entries when it is BOUND; null when the scope is unbound.</param>
    /// <returns>The decision.</returns>
    /// <remarks>Steps: see the file header (the rows in order; row 4 covers SampleRequest and TestRequest as well as BrowserSecureText, and row 4b refuses every purpose of an unbound Relational scope: WB-F02). A null host in the query is HostInvalid.</remarks>
    public static CredentialHostDecision Decide(CredentialHostQuery query, CredentialHostList? list)
    {
        if (query.Host is null)
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.HostInvalid);
        }

        if (!IsValidScopeName(query.ScopeName) || !IsValidTargetType(query.TargetType))
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.ScopeInvalid);
        }

        if (list is not null)
        {
            foreach (var entry in list.Entries)
            {
                if (Matches(entry.Pattern, query.Host))
                {
                    return CredentialHostDecision.Allowed(entry.EntryId);
                }
            }

            return CredentialHostDecision.Refuse(CredentialHostRefusal.HostNotListed);
        }

        if (query.RevisionState != CredentialRevisionState.Active)
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.NoListDraft);
        }

        return string.Equals(query.TargetType, CredentialHostNormalizer.RelationalTargetType, StringComparison.OrdinalIgnoreCase)
            || query.Purpose is CredentialHostPurpose.BrowserSecureText or CredentialHostPurpose.SampleRequest or CredentialHostPurpose.TestRequest or CredentialHostPurpose.MailboxIntake
            ? CredentialHostDecision.Refuse(CredentialHostRefusal.NoListNotPermitted)
            : CredentialHostDecision.LegacyAllow;
    }
}
