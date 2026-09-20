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

    /// <summary>Assigns every field directly - only reachable through <see cref="Allow"/>/<see cref="Deny"/> below, never called with an inconsistent Result/DenyReason pairing.</summary>
    /// <param name="result">Allow or Deny.</param>
    /// <param name="denyReason">The structured deny reason, or None for Allow.</param>
    /// <param name="reasonText">Human-readable explanation.</param>
    private PolicyDecision(PolicyDecisionResult result, CredentialDenyReason denyReason, string reasonText)
    {
        Result = result;
        DenyReason = denyReason;
        ReasonText = reasonText;
    }

    /// <summary>Builds an Allow decision.</summary>
    /// <param name="reasonText">Why the request was allowed - written to the audit log alongside the decision.</param>
    public static PolicyDecision Allow(string reasonText) =>
        new(PolicyDecisionResult.Allow, CredentialDenyReason.None, reasonText);

    /// <summary>Builds a Deny decision.</summary>
    /// <param name="reason">The structured reason - must not be <see cref="CredentialDenyReason.None"/>.</param>
    /// <param name="reasonText">Human-readable explanation, written to the audit log.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="reason"/> is <see cref="CredentialDenyReason.None"/>.</exception>
    public static PolicyDecision Deny(CredentialDenyReason reason, string reasonText)
    {
        if (reason == CredentialDenyReason.None)
        {
            throw new ArgumentException("A Deny decision must carry an actual deny reason.", nameof(reason));
        }

        return new PolicyDecision(PolicyDecisionResult.Deny, reason, reasonText);
    }
}
