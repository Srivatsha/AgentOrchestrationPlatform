// File: ILlmGateway.cs
// Exact contract and Steps from component-technical-specification.md §9's Core contracts block -
// the single entry point the Agent Harness (and nothing else) calls. Implemented by
// Services.LlmGatewayService.

using AgentPlatform.LlmGateway.Application.Dtos;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>Entry point the Agent Harness calls; composes routing, limits, redaction, and telemetry around a provider call.</summary>
public interface ILlmGateway
{
    /// <summary>
    /// Runs <paramref name="request"/> through the full Gateway pipeline and returns the result.
    /// </summary>
    /// <param name="request">The request to complete.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>The normalized response, including its budget status.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Run IRedactionFilter over the outbound prompt, masking any
    ///    field tagged sensitive by the calling context (e.g. data
    ///    pulled from a mainframe screen in this run).
    /// 2. Resolve a route via IModelRoutingPolicy.
    /// 3. Acquire a rate-limit token via IRateLimiter for the resolved
    ///    provider; if unavailable, queue with backoff rather than fail
    ///    immediately, up to a configured max wait.
    /// 4. Call the resolved ILlmProviderClient inside a circuit breaker.
    /// 5. Record token counts and cost against the run's budget; if the
    ///    run's per-workflow token budget is now exceeded, mark the
    ///    result accordingly so the caller can halt gracefully.
    /// 6. Emit an OpenInference-shaped span via ILlmSpanEmitter, tagged
    ///    with RunId, NodeId, and TenantId, regardless of success/failure.
    /// 7. Return the (possibly redacted-on-the-way-back) response.
    /// </remarks>
    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct);
}
