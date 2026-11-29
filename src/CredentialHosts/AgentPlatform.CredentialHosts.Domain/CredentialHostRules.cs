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
//   9. DRAFT revision, Test or Discover purpose (Option 2, owner 2026-11-25), destination EXACTLY equals a current Approved destination of the scope
//                                                                -> Allow (hostPolicy ApprovedDestination), submitted or not. Never for a run purpose.
//  10. DRAFT revision (D1): no open submission                   -> Refuse / NotSubmitted
//      10a. the scope was EVER approved (some revision on the pair is Active or Superseded, any connection, archived included):
//                           the Draft's destination is a CURRENT approved destination (Approved)   -> Allow
//                           otherwise (open claims are ignored entirely)                           -> Refuse / ScopeBoundElsewhere
//      10b. fresh scope (never approved): take the EARLIEST submission time among all Pending submissions on the pair, the Draft's own included:
//                           every Pending submission at that earliest time names the Draft's destination -> Allow
//                           otherwise                                                               -> Refuse / ScopeBoundElsewhere
// Two separate sets, never merged (SE-D09/SE-D10, Security Architect ruling 2026-11-25, revision cycle 2), for the tenant and the same (target type, scope):
//   * Approved: the destination of each connection's CURRENT Active revision, archived connections included (archiving never frees a destination a second person approved).
//     Superseded revisions are NOT matchable: a retired destination (a decommissioned or compromised server) never comes back without a second person (SE-D10).
//   * Claims: other revisions' Pending submissions with their submission times. They count ONLY before the scope's first approval, and only the earliest ones: a later claim
//     is delivered only at the destination the earliest claimant chose (it widens nothing); a later claim elsewhere is refused, and a refused claim never makes another
//     claim deliverable (SE-D09: no chain of claims). A tie at the earliest time with different destinations refuses every claimant. Withdrawn, superseded or discarded
//     claims never count.
// An unnormalisable destination in either set never matches (fail closed). Residual (owner decision pending, threat model section 14 R-D5, SE-D02): before a scope's first
// approval, the maker of the earliest submitted Draft can test its credential at that Draft's own destination.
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

    /// <summary>True for the Test and Discover (probe) purposes that Option 2 covers: a connection test, a wizard sample or test request, a database introspection. Never a run call, browser secure text, mailbox intake or a query test (SE-B02: QueryTest reads data and is not a probe).</summary>
    /// <param name="purpose">The purpose.</param>
    /// <returns>True for ConnectionTest, SampleRequest, TestRequest and Introspection.</returns>
    public static bool IsProbePurpose(CredentialHostPurpose purpose) =>
        purpose is CredentialHostPurpose.ConnectionTest or CredentialHostPurpose.SampleRequest or CredentialHostPurpose.TestRequest or CredentialHostPurpose.Introspection;

    /// <summary>The binding rule.</summary>
    /// <param name="query">The question.</param>
    /// <param name="binding">What the server read about the query's revision; null when the revision is unknown to the tenant.</param>
    /// <returns>The decision.</returns>
    /// <remarks>
    /// Steps: see the file header, rows 1 to 10, in order. For a submitted Draft:
    /// 1. Ever-approved scope: allow only at a current approved destination; claims are ignored.
    /// 2. Fresh scope: find the earliest Pending submission time (own included); allow only when every claim at that time (the Draft's own counts as matching) names the Draft's destination.
    /// </remarks>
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

        if (query.Purpose == CredentialHostPurpose.MailboxSend)
        {
            // build-send-email-step: a send is decided on the revision's SMTP destination only. A Draft never sends (nothing approved it); the IMAP destination never matches.
            if (isDraft)
            {
                return CredentialHostDecision.Refuse(CredentialHostRefusal.RevisionNotUsable);
            }

            if (binding.SendDestination is null)
            {
                return CredentialHostDecision.Refuse(CredentialHostRefusal.SendNotApproved);
            }

            return binding.SendDestination.SameDestination(query.Host) ? CredentialHostDecision.Allowed : CredentialHostDecision.Refuse(CredentialHostRefusal.DestinationMismatch);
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

        var destination = binding.Destination;

        // Option 2 (owner, 2026-11-25): a Draft Test or Discover at EXACTLY a current approved destination of the scope needs no submission.
        if (IsProbePurpose(query.Purpose) && binding.Approved.Any(approved => destination.SameDestination(approved)))
        {
            return CredentialHostDecision.ApprovedDestinationFor(binding.HasOpenSubmission);
        }

        if (!binding.HasOpenSubmission)
        {
            return CredentialHostDecision.Refuse(CredentialHostRefusal.NotSubmitted);
        }

        if (binding.ScopeEverApproved)
        {
            return binding.Approved.Any(approved => destination.SameDestination(approved))
                ? CredentialHostDecision.Allowed
                : CredentialHostDecision.Refuse(CredentialHostRefusal.ScopeBoundElsewhere);
        }

        var earliest = binding.OpenSubmittedAt!.Value;
        foreach (var claim in binding.Claims)
        {
            if (claim.SubmittedAt < earliest)
            {
                earliest = claim.SubmittedAt;
            }
        }

        return binding.Claims.Where(claim => claim.SubmittedAt == earliest).All(claim => destination.SameDestination(claim.Destination))
            ? CredentialHostDecision.Allowed
            : CredentialHostDecision.Refuse(CredentialHostRefusal.ScopeBoundElsewhere);
    }
}
