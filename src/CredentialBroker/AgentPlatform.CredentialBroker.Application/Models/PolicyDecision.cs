// File: PolicyDecision.cs
// IPolicyEvaluator.EvaluateAsync's return shape, per component-technical-specification.md
// §11: "Return Allow or Deny with a reason string, always logged regardless of outcome."
// Carries both the free-form reason text the spec asks for and the structured
// CredentialDenyReason this chunk added so tests and callers can branch on the reason without
// parsing prose (see CredentialDenyReason.cs's header).

namespace AgentPlatform.CredentialBroker.Application.Models;

using AgentPlatform.CredentialBroker.Domain.Enums;

/// <summary>The outcome of one <c>IPolicyEvaluator.EvaluateAsync</c> call.</summary>
public sealed record PolicyDecision
{
    /// <summary>Whether the request may proceed.</summary>
    public PolicyDecisionResult Result { get; }

    /// <summary>The structured reason - <see cref="CredentialDenyReason.None"/> for an Allow decision.</summary>
    public CredentialDenyReason DenyReason { get; }

    /// <summary>Human-readable explanation, always populated (even for Allow, e.g. "authorized"), always written to the audit log.</summary>
    public string ReasonText { get; }

    /// <summary>
    /// build-connection-wizard: the host policy outcome when a host decision was made (Bound, Unbound, or a refusal code such as DestinationMismatch or NotSubmitted);
    /// null when no host decision applied (a legacy request with no connection and no list). Written to the platform audit as the <c>hostPolicy</c> attribute.
    /// </summary>
    public string? HostPolicy { get; }

    /// <summary>WB-F01(b): the normalised host name the Broker's host decision was made on (a relational connection's server), returned to the Runner in the lease response; null when no destination applied.</summary>
    public string? ApprovedHost { get; private init; }

    /// <summary>WB-F01(b): the port the host decision was made on; null when no destination applied.</summary>
    public int? ApprovedPort { get; private init; }

    /// <summary>
    /// build-project-connections D4: the project link that decided a lease for a connection. On an Allow, <see cref="ProjectLinkIssue.IssuedScope"/> is the pair to issue (the link revision's frozen pair);
    /// on a link denial the ids (when a link was found) are kept for the audit. Null for every request the link check does not apply to.
    /// </summary>
    public ProjectLinkIssue? Link { get; private init; }

    /// <summary>Returns this decision carrying the project link that decided it.</summary>
    /// <param name="link">The link, revision and pair to issue.</param>
    /// <returns>A copy with <see cref="Link"/> set.</returns>
    public PolicyDecision WithLink(ProjectLinkIssue link) => this with { Link = link };

    /// <summary>Assigns every field directly - only reachable through <see cref="Allow"/>/<see cref="Deny"/> below, never called with an inconsistent Result/DenyReason pairing.</summary>
    /// <param name="result">Allow or Deny.</param>
    /// <param name="denyReason">The structured deny reason, or None for Allow.</param>
    /// <param name="reasonText">Human-readable explanation.</param>
    /// <param name="hostPolicy">The host policy outcome, or null.</param>
    private PolicyDecision(PolicyDecisionResult result, CredentialDenyReason denyReason, string reasonText, string? hostPolicy)
    {
        Result = result;
        DenyReason = denyReason;
        ReasonText = reasonText;
        HostPolicy = hostPolicy;
    }

    /// <summary>Builds an Allow decision.</summary>
    /// <param name="reasonText">Why the request was allowed - written to the audit log alongside the decision.</param>
    /// <param name="hostPolicy">The host policy outcome to audit, or null when none applied.</param>
    public static PolicyDecision Allow(string reasonText, string? hostPolicy = null) =>
        new(PolicyDecisionResult.Allow, CredentialDenyReason.None, reasonText, hostPolicy);

    /// <summary>Builds an Allow decision that records the destination the host decision was made on (WB-F01(b)).</summary>
    /// <param name="reasonText">Why the request was allowed.</param>
    /// <param name="hostPolicy">The host policy outcome to audit.</param>
    /// <param name="approvedHost">The normalised host name that was decided on.</param>
    /// <param name="approvedPort">The port that was decided on.</param>
    /// <returns>The decision.</returns>
    public static PolicyDecision Allow(string reasonText, string? hostPolicy, string? approvedHost, int? approvedPort) =>
        new(PolicyDecisionResult.Allow, CredentialDenyReason.None, reasonText, hostPolicy) { ApprovedHost = approvedHost, ApprovedPort = approvedPort };

    /// <summary>Builds a Deny decision.</summary>
    /// <param name="reason">The structured reason - must not be <see cref="CredentialDenyReason.None"/>.</param>
    /// <param name="reasonText">Human-readable explanation, written to the audit log.</param>
    /// <param name="hostPolicy">The host policy refusal code to audit, or null.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="reason"/> is <see cref="CredentialDenyReason.None"/>.</exception>
    public static PolicyDecision Deny(CredentialDenyReason reason, string reasonText, string? hostPolicy = null)
    {
        if (reason == CredentialDenyReason.None)
        {
            throw new ArgumentException("A Deny decision must carry an actual deny reason.", nameof(reason));
        }

        return new PolicyDecision(PolicyDecisionResult.Deny, reason, reasonText, hostPolicy);
    }
}
