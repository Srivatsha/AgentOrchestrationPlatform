// File: FallbackChainTests.cs
// This chunk's Definition of Done, verified literally: "Fallback chain tested by simulating a
// primary-provider outage and asserting the secondary is used." Unlike DefaultModelRoutingPolicyTests
// (which isolates the routing policy behind fakes), this wires the REAL
// ConfigurationTenantRoutingTableProvider, REAL PollyCircuitBreakerGate, REAL
// InMemoryLlmProviderRegistry, and REAL DefaultModelRoutingPolicy together behind a REAL
// LlmGatewayService - only the two provider clients themselves are FakeLlmProviderClient (the
// documented, deterministic stand-in for a live provider; see that class's own header). This is
// the closest thing to an end-to-end proof of the fallback chain this environment can produce
// without a live provider.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Services;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

public sealed class FallbackChainTests
{
    /// <summary>
    /// Simulates a primary-provider outage (enough consecutive faults to trip the real Polly
    /// circuit breaker), then asserts the very next call is served by the secondary provider -
    /// end to end through LlmGatewayService, not just the routing policy in isolation.
    /// </summary>
    [Fact]
    public async Task CompleteAsync_PrimaryProviderOutage_TripsBreaker_AndFallsBackToSecondary()
    {
        var routingOptions = Options.Create(new LlmRoutingOptions
        {
            DefaultChainsByComplexityHint = new Dictionary<string, List<RoutingCandidateOptions>>
            {
                ["classification"] = new() { new RoutingCandidateOptions("primary", "model-a"), new RoutingCandidateOptions("secondary", "model-b") }
            }
        });
        var gatewayOptions = Options.Create(new LlmGatewayOptions
        {
            DefaultCircuitBreaker = new CircuitBreakerSettings(FailureRatio: 0.5, MinimumThroughput: 2)
            {
                SamplingDuration = TimeSpan.FromSeconds(30),
                BreakDuration = TimeSpan.FromMinutes(5) // stays open for the rest of this test
            }
        });

        var primary = new FakeLlmProviderClient("primary") { FaultCountRemaining = 2 }; // enough faults to trip MinimumThroughput=2 at FailureRatio=0.5
        var secondary = new FakeLlmProviderClient("secondary");

        var routingTableProvider = new ConfigurationTenantRoutingTableProvider(routingOptions);
        var circuitBreakerGate = new PollyCircuitBreakerGate(gatewayOptions);
        var providerRegistry = new InMemoryLlmProviderRegistry(new ILlmProviderClient[] { primary, secondary });
        var routingPolicy = new DefaultModelRoutingPolicy(routingTableProvider, circuitBreakerGate, providerRegistry, new ThrowingKeyResolver(), new FixedSettingsStore(false), NullLogger<DefaultModelRoutingPolicy>.Instance);

        var gateway = new LlmGatewayService(
            new MarkingPromptRedactor(),
            routingPolicy,
            new FixedRateLimiter(acquires: true),
            circuitBreakerGate,
            new FixedTenantTokenBudgetGuard(BudgetStatus.Ok),
            new RecordingTelemetryPublisher(),
            TimeSpan.FromSeconds(1),
            NullLogger<LlmGatewayService>.Instance);

        var request = new LlmRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "classification", new[] { new LlmMessage("user", "hello") });

        // Two calls against a failing primary trip the breaker (both individually surface as
        // graceful error responses per CompleteAsync's own contract, not raw exceptions).
        var first = await gateway.CompleteAsync(request, CancellationToken.None);
        var second = await gateway.CompleteAsync(request, CancellationToken.None);
        Assert.True(first.IsError);
        Assert.True(second.IsError);
        Assert.True(circuitBreakerGate.IsOpen("primary"));

        // The THIRD call is where the fallback proves itself: routing now skips the broken
        // primary and resolves straight to the secondary, which succeeds.
        var third = await gateway.CompleteAsync(request, CancellationToken.None);

        Assert.False(third.IsError);
        Assert.Equal("secondary", third.ProviderId);
        Assert.Equal(2, primary.ReceivedRequests.Count); // only the two failed attempts - the third call never reached the broken primary
        Assert.Single(secondary.ReceivedRequests);
    }
}
