// File: AlwaysDenyPolicyEvaluator.cs
// A fake IPolicyEvaluator that always denies, for exactly one reason: driving
// CredentialBrokerServiceTests' retry-storm scenario, which needs to isolate "does
// CredentialBrokerService ever issue on a Deny" from "does PolicyEvaluatorService correctly
// compute Deny" (the latter is PolicyEvaluatorServiceTests' own job).

namespace AgentPlatform.CredentialBroker.Tests.Fakes;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.Enums;

/// <summary>An <see cref="IPolicyEvaluator"/> fake that denies every request, unconditionally.</summary>
public sealed class AlwaysDenyPolicyEvaluator : IPolicyEvaluator
{
    private int _evaluateCallCount;

    /// <summary>How many times <see cref="EvaluateAsync"/> has been called.</summary>
    public int EvaluateCallCount => _evaluateCallCount;

    /// <inheritdoc/>
    public Task<PolicyDecision> EvaluateAsync(CredentialRequest request)
    {
        Interlocked.Increment(ref _evaluateCallCount);
        return Task.FromResult(PolicyDecision.Deny(CredentialDenyReason.RunNotActive, "Always-deny fixture."));
    }
}
