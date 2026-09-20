// File: FixedDecisionPolicyEvaluator.cs
// A fake IPolicyEvaluator that always returns a caller-supplied PolicyDecision - used where a
// test needs a SPECIFIC decision (e.g. a particular CredentialDenyReason) rather than the
// always-Allow or always-Deny fakes already in this folder.

namespace AgentPlatform.CredentialBroker.Tests.Fakes;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;

/// <summary>An <see cref="IPolicyEvaluator"/> fake that always returns a fixed, caller-supplied decision.</summary>
public sealed class FixedDecisionPolicyEvaluator : IPolicyEvaluator
{
    private readonly PolicyDecision _decision;

    /// <summary>Creates the fake, always returning <paramref name="decision"/>.</summary>
    /// <param name="decision">The decision every call to <see cref="EvaluateAsync"/> returns.</param>
    public FixedDecisionPolicyEvaluator(PolicyDecision decision) => _decision = decision;

    /// <inheritdoc/>
    public Task<PolicyDecision> EvaluateAsync(CredentialRequest request) => Task.FromResult(_decision);
}
