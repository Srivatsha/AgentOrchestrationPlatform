// File: IPolicyEvaluator.cs
// Exact contract from component-technical-specification.md §11 - kept verbatim (signature and
// Steps remarks) so this component's implementation is checkable line-for-line against the
// spec at Architect review, and so nothing else in the platform ever calls Vault/CyberArk or
// checks run/scope/quota state itself: this is the one place that decision gets made.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Application.Models;

/// <summary>Decides whether a run may check out a given credential right now.</summary>
public interface IPolicyEvaluator
{
    /// <summary>
    /// Evaluates a single credential request against real, current platform state - never the
    /// caller's own claims about that state.
    /// </summary>
    /// <param name="request">The run, scope, and optional requested TTL being evaluated.</param>
    /// <returns>An Allow or Deny <see cref="PolicyDecision"/>, always carrying a reason.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Confirm the requesting RunId corresponds to an actually
    ///    Running orchestration (query the Registry/run-history, not
    ///    the caller's self-reported state).
    /// 2. Confirm the workflow version this run is executing is
    ///    authorized to use this specific credential scope (declared at
    ///    authoring time in the graph, checked here at runtime).
    /// 3. Confirm the tenant's active-credential quota isn't exceeded.
    /// 4. Return Allow or Deny with a reason string, always logged
    ///    regardless of outcome.
    /// </remarks>
    Task<PolicyDecision> EvaluateAsync(CredentialRequest request);
}
