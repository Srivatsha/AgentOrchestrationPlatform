// File: PollyCircuitBreakerGateTests.cs
// Real tests of PollyCircuitBreakerGate - exercising the actual Polly v8 ResiliencePipeline this
// class wraps, per middleware-api-agent.md's "circuit breakers (Polly) around every outbound call"
// guidance.

using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

using Microsoft.Extensions.Options;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

public sealed class PollyCircuitBreakerGateTests
{
    /// <summary>
    /// Builds a real <see cref="PollyCircuitBreakerGate"/> over a single default circuit-breaker
    /// configuration. Polly's own <c>CircuitBreakerStrategyOptions</c> hard-validates
    /// <c>BreakDuration</c> to at least 500ms (a real, discovered-by-running-the-tests constraint,
    /// not documented in this component's own spec) - every caller below uses a value comfortably
    /// above that floor.
    /// </summary>
    /// <param name="failureRatio">The fraction of calls that must fault to trip the breaker.</param>
    /// <param name="minimumThroughput">The minimum call count before the ratio is evaluated.</param>
    /// <param name="breakDurationMs">How long the breaker stays open, in milliseconds.</param>
    /// <returns>The constructed gate.</returns>
    private static PollyCircuitBreakerGate CreateGate(double failureRatio = 0.5, int minimumThroughput = 2, int breakDurationMs = 600)
    {
        var options = new LlmGatewayOptions
        {
            DefaultCircuitBreaker = new CircuitBreakerSettings(FailureRatio: failureRatio, MinimumThroughput: minimumThroughput)
            {
                SamplingDuration = TimeSpan.FromSeconds(10),
                BreakDuration = TimeSpan.FromMilliseconds(breakDurationMs)
            }
        };
        return new PollyCircuitBreakerGate(Options.Create(options));
    }

    /// <summary>A run of successful calls never trips the breaker - IsOpen stays false throughout.</summary>
    [Fact]
    public async Task ExecuteAsync_AllSuccesses_CircuitStaysClosed()
    {
        var gate = CreateGate();

        for (var i = 0; i < 5; i++)
        {
            var result = await gate.ExecuteAsync("providerA", _ => Task.FromResult(42), CancellationToken.None);
            Assert.Equal(42, result);
        }

        Assert.False(gate.IsOpen("providerA"));
    }

    /// <summary>Enough consecutive failures within the sampling window (meeting MinimumThroughput at the configured FailureRatio) trips the breaker open.</summary>
    [Fact]
    public async Task ExecuteAsync_RepeatedFailures_TripsCircuitOpen()
    {
        var gate = CreateGate(failureRatio: 0.5, minimumThroughput: 2);

        for (var i = 0; i < 2; i++)
        {
            await Assert.ThrowsAsync<LlmProviderCallException>(() =>
                gate.ExecuteAsync<int>("providerA", _ => throw new InvalidOperationException("simulated failure"), CancellationToken.None));
        }

        Assert.True(gate.IsOpen("providerA"));
    }

    /// <summary>Once open, ExecuteAsync fails fast with a wrapped BrokenCircuitException-derived error and never invokes the caller's action at all.</summary>
    [Fact]
    public async Task ExecuteAsync_WhileCircuitOpen_FailsFast_WithoutInvokingAction()
    {
        var gate = CreateGate(failureRatio: 0.5, minimumThroughput: 2);
        for (var i = 0; i < 2; i++)
        {
            await Assert.ThrowsAsync<LlmProviderCallException>(() =>
                gate.ExecuteAsync<int>("providerA", _ => throw new InvalidOperationException("simulated failure"), CancellationToken.None));
        }
        Assert.True(gate.IsOpen("providerA"));

        var actionInvoked = false;
        await Assert.ThrowsAsync<LlmProviderCallException>(() =>
            gate.ExecuteAsync<int>("providerA", _ => { actionInvoked = true; return Task.FromResult(1); }, CancellationToken.None));

        Assert.False(actionInvoked);
    }

    /// <summary>After BreakDuration elapses, the breaker allows a half-open trial call through, and a success closes it again.</summary>
    [Fact]
    public async Task ExecuteAsync_AfterBreakDurationElapses_AllowsHalfOpenTrial_AndRecovers()
    {
        var gate = CreateGate(failureRatio: 0.5, minimumThroughput: 2, breakDurationMs: 600);
        for (var i = 0; i < 2; i++)
        {
            await Assert.ThrowsAsync<LlmProviderCallException>(() =>
                gate.ExecuteAsync<int>("providerA", _ => throw new InvalidOperationException("simulated failure"), CancellationToken.None));
        }
        Assert.True(gate.IsOpen("providerA"));

        await Task.Delay(900); // longer than BreakDuration (600ms)

        var result = await gate.ExecuteAsync("providerA", _ => Task.FromResult(99), CancellationToken.None);

        Assert.Equal(99, result);
        Assert.False(gate.IsOpen("providerA"));
    }

    /// <summary>Tripping one provider's breaker never affects a different provider id's own, independent breaker state.</summary>
    [Fact]
    public async Task ExecuteAsync_DifferentProviders_HaveIndependentBreakerState()
    {
        var gate = CreateGate(failureRatio: 0.5, minimumThroughput: 2);
        for (var i = 0; i < 2; i++)
        {
            await Assert.ThrowsAsync<LlmProviderCallException>(() =>
                gate.ExecuteAsync<int>("providerA", _ => throw new InvalidOperationException("simulated failure"), CancellationToken.None));
        }

        Assert.True(gate.IsOpen("providerA"));
        Assert.False(gate.IsOpen("providerB"));

        var result = await gate.ExecuteAsync("providerB", _ => Task.FromResult(7), CancellationToken.None);
        Assert.Equal(7, result);
    }
}
