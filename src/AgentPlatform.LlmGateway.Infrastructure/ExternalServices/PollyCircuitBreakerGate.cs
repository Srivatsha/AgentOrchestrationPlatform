// File: PollyCircuitBreakerGate.cs
// The real ICircuitBreakerGate, backed by Polly v8's ResiliencePipeline + CircuitBreakerStrategy -
// per middleware-api-agent.md's reliability guidance ("Rate limiting, timeouts, and circuit
// breakers (Polly) around every outbound call this chunk makes - a degraded downstream dependency
// must not cascade"). One pipeline (and one CircuitBreakerStateProvider, which is what lets
// IsOpen answer without executing a call) is built lazily per provider id.

using System.Collections.Concurrent;

using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;

using Microsoft.Extensions.Options;

using Polly;
using Polly.CircuitBreaker;

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

/// <summary>
/// Per-provider circuit breaker over Polly v8's <see cref="ResiliencePipeline"/>. Trips open after
/// a configured run of consecutive failures within a sampling window, and stays open for a
/// configured break duration before allowing a single half-open trial call through.
/// </summary>
public sealed class PollyCircuitBreakerGate : ICircuitBreakerGate
{
    private sealed record ProviderPipeline(ResiliencePipeline Pipeline, CircuitBreakerStateProvider StateProvider);

    private readonly ConcurrentDictionary<string, ProviderPipeline> _pipelines = new();
    private readonly LlmGatewayOptions _options;

    /// <summary>Creates the gate, reading per-provider circuit-breaker configuration from <see cref="LlmGatewayOptions"/>.</summary>
    /// <param name="options">The Gateway's configured circuit-breaker settings.</param>
    public PollyCircuitBreakerGate(IOptions<LlmGatewayOptions> options)
    {
        _options = options.Value;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Get-or-create this provider's Polly pipeline/state-provider pair.
    /// 2. Read the state provider's CircuitState directly - this does not execute a call, so
    ///    IModelRoutingPolicy can check provider health before even attempting one.
    /// 3. Treat Open and Isolated as "should skip"; Closed and HalfOpen are treated as available
    ///    (HalfOpen means Polly itself will allow exactly one trial call through when ExecuteAsync
    ///    is next invoked - blocking it here would defeat the breaker's own recovery probing).
    /// </remarks>
    public bool IsOpen(string providerId)
    {
        try
        {
            var state = _pipelines.GetOrAdd(providerId, CreatePipelineFor).StateProvider.CircuitState;
            return state is CircuitState.Open or CircuitState.Isolated;
        }
        catch (Exception)
        {
            // Fail closed on the routing decision itself: if this provider's breaker cannot even
            // be constructed (a misconfigured CircuitBreakerSettings entry), treat it the same as
            // "circuit open" so IModelRoutingPolicy skips straight to the next fallback candidate
            // rather than letting a configuration error surface as an unhandled exception here.
            return true;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Get-or-create this provider's pipeline.
    /// 2. Execute the action through it - Polly records the outcome (success/fault) against the
    ///    breaker's own failure-ratio window, tripping it open once the configured threshold is met.
    /// 3. Normalize any fault (including Polly's own BrokenCircuitException when the breaker is
    ///    already open) into LlmProviderCallException, so callers never need to know Polly's own
    ///    exception vocabulary.
    /// </remarks>
    public async Task<T> ExecuteAsync<T>(string providerId, Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        try
        {
            // Pipeline creation (which validates CircuitBreakerSettings and throws a real
            // ValidationException on a misconfigured value - discovered by this class's own test
            // suite hitting Polly's undocumented-in-our-spec 500ms BreakDuration floor) is
            // deliberately INSIDE this try block, not before it: a bad configuration must degrade
            // into the same uniform LlmProviderCallException every other failure produces, not
            // escape as a raw framework exception the caller has no reason to expect.
            var pipeline = _pipelines.GetOrAdd(providerId, CreatePipelineFor).Pipeline;
            return await pipeline.ExecuteAsync(async innerCt => await action(innerCt).ConfigureAwait(false), ct).ConfigureAwait(false);
        }
        catch (BrokenCircuitException ex)
        {
            throw new LlmProviderCallException(providerId, isRateLimitError: false,
                $"Circuit breaker for provider {providerId} is open.", ex);
        }
        catch (LlmProviderCallException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new LlmProviderCallException(providerId, isRateLimitError: false,
                $"Provider {providerId} call failed: {ex.Message}", ex);
        }
    }

    /// <summary>Builds a fresh pipeline/state-provider pair for a provider, using its configured breaker settings or the Gateway-wide default.</summary>
    /// <param name="providerId">The provider id the new pipeline is scoped to.</param>
    /// <returns>The pipeline plus the state provider that can answer <see cref="ICircuitBreakerGate.IsOpen"/> without executing a call.</returns>
    private ProviderPipeline CreatePipelineFor(string providerId)
    {
        var settings = _options.CircuitBreakers.TryGetValue(providerId, out var configured)
            ? configured
            : _options.DefaultCircuitBreaker;

        var stateProvider = new CircuitBreakerStateProvider();

        var pipeline = new ResiliencePipelineBuilder()
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions
            {
                FailureRatio = settings.FailureRatio,
                SamplingDuration = settings.SamplingDuration,
                MinimumThroughput = settings.MinimumThroughput,
                BreakDuration = settings.BreakDuration,
                StateProvider = stateProvider
            })
            .Build();

        return new ProviderPipeline(pipeline, stateProvider);
    }
}
