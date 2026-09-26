// File: NoAvailableLlmProviderException.cs
// Thrown by IModelRoutingPolicy.ResolveAsync when every provider configured for a tenant's
// routing table is currently circuit-broken (see PollyCircuitBreakerGate). This is a genuine,
// caller-visible failure mode distinct from a per-call provider fault (LlmProviderCallException) -
// it means the Gateway could not even attempt a call, so the caller (the Agent Harness) should
// treat it as "no model is currently reachable for this tenant," not retry the same request in a
// tight loop.

namespace AgentPlatform.LlmGateway.Domain.Exceptions;

/// <summary>
/// Thrown when <see cref="Application.Interfaces.IModelRoutingPolicy.ResolveAsync"/> finds every
/// provider in the resolved tenant's fallback chain circuit-broken.
/// </summary>
public sealed class NoAvailableLlmProviderException : Exception
{
    /// <summary>The provider ids that were tried, in fallback order, and found unavailable.</summary>
    public IReadOnlyList<string> AttemptedProviderIds { get; }

    /// <summary>
    /// Creates the exception naming every provider id the routing policy tried before giving up.
    /// </summary>
    /// <param name="attemptedProviderIds">The provider ids tried, in fallback order.</param>
    public NoAvailableLlmProviderException(IReadOnlyList<string> attemptedProviderIds)
        : base($"No available LLM provider: all {attemptedProviderIds.Count} configured provider(s) are circuit-broken ({string.Join(", ", attemptedProviderIds)}).")
    {
        AttemptedProviderIds = attemptedProviderIds;
    }
}
