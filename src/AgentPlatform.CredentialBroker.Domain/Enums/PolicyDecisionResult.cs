// File: PolicyDecisionResult.cs
// The two outcomes IPolicyEvaluator can ever return. Deliberately a closed, two-value enum
// rather than a free-form status string: fail-closed means every code path that isn't
// provably Allow must be treated as Deny, and a two-value enum makes "provably Allow" the
// only way to reach the issuance branch in CredentialBrokerService.

namespace AgentPlatform.CredentialBroker.Domain.Enums;

/// <summary>The outcome of a single policy evaluation.</summary>
public enum PolicyDecisionResult
{
    /// <summary>The request may proceed to credential issuance.</summary>
    Allow,

    /// <summary>The request must not proceed - never issue a credential for a Deny result.</summary>
    Deny
}
