// File: ICircuitBreakerGate.cs
// The port IModelRoutingPolicy consults for Step 3 ("If the preferred provider is circuit-broken,
// fall back to the next configured provider in order") and LlmGatewayService wraps the actual
// provider call in (§9 Step 4: "Call the resolved ILlmProviderClient inside a circuit breaker").
// The concrete implementation (Infrastructure/ExternalServices/PollyCircuitBreakerGate) is backed
// by real Polly v8 ResiliencePipeline + CircuitBreakerStateProvider instances, one per provider -
// per middleware-api-agent.md's reliability guidance ("Rate limiting, timeouts, and circuit
// breakers (Polly) around every outbound call").

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>
/// Per-provider circuit breaker: lets the routing policy check a provider's health before
/// attempting a call, and wraps the actual call so a run of failures trips the breaker.
/// </summary>
public interface ICircuitBreakerGate
{
    /// <summary>
    /// Whether <paramref name="providerId"/>'s circuit is currently open (or isolated) - i.e.
    /// calls to it should be skipped in favor of the next fallback candidate.
    /// </summary>
    /// <param name="providerId">The provider to check.</param>
    /// <returns><see langword="true"/> if calls to this provider should currently be avoided.</returns>
    bool IsOpen(string providerId);

    /// <summary>
    /// Executes <paramref name="action"/> through <paramref name="providerId"/>'s circuit
    /// breaker, recording the outcome so repeated failures trip the breaker open.
    /// </summary>
    /// <typeparam name="T">The action's result type.</typeparam>
    /// <param name="providerId">The provider whose breaker state this call affects.</param>
    /// <param name="action">The provider call to execute.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>The action's result, if it succeeded.</returns>
    /// <exception cref="AgentPlatform.LlmGateway.Domain.Exceptions.LlmProviderCallException">
    /// Thrown when <paramref name="action"/> faults, or when the breaker is already open for
    /// <paramref name="providerId"/> (fails fast without invoking <paramref name="action"/>).
    /// </exception>
    Task<T> ExecuteAsync<T>(string providerId, Func<CancellationToken, Task<T>> action, CancellationToken ct);
}
