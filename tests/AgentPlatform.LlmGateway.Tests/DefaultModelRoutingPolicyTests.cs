// File: DefaultModelRoutingPolicyTests.cs
// Unit tests of DefaultModelRoutingPolicy's own fallback-selection logic, isolated from the real
// Polly/configuration-backed implementations of its collaborators via the fakes in
// Fakes/RoutingTestDoubles.cs. FallbackChainTests (separate file) proves the same behavior end to
// end through the real PollyCircuitBreakerGate and ConfigurationTenantRoutingTableProvider, per
// this chunk's Definition of Done.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Application.Services;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

public sealed class DefaultModelRoutingPolicyTests
{
    /// <summary>Builds a minimal single-message normalized request under the "classification" complexity hint.</summary>
    /// <returns>The constructed <see cref="LlmRequest"/>.</returns>
    private static LlmRequest BuildRequest() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "classification", new[] { new LlmMessage("user", "hi") });

    /// <summary>When the primary candidate's circuit is closed, it is the one resolved - no fallback needed.</summary>
    [Fact]
    public async Task ResolveAsync_PrimaryHealthy_ResolvesToPrimary()
    {
        var primary = new FakeLlmProviderClient("primary");
        var secondary = new FakeLlmProviderClient("secondary");
        var policy = new DefaultModelRoutingPolicy(
            new FixedRoutingTableProvider(new RoutingTableEntry("primary", "model-a"), new RoutingTableEntry("secondary", "model-b")),
            new ConfigurableCircuitBreakerGate(),
            new FixedProviderRegistry(primary, secondary),
            new ThrowingKeyResolver(), new FixedSettingsStore(false), NullLogger<DefaultModelRoutingPolicy>.Instance);

        var route = await policy.ResolveAsync(BuildRequest());

        Assert.Same(primary, route.Client);
        Assert.Equal("model-a", route.ModelId);
    }

    /// <summary>Step 3 of IModelRoutingPolicy.ResolveAsync: a circuit-broken primary is skipped in favor of the next configured candidate.</summary>
    [Fact]
    public async Task ResolveAsync_PrimaryCircuitBroken_FallsBackToSecondary()
    {
        var primary = new FakeLlmProviderClient("primary");
        var secondary = new FakeLlmProviderClient("secondary");
        var breakerGate = new ConfigurableCircuitBreakerGate();
        breakerGate.MarkOpen("primary");

        var policy = new DefaultModelRoutingPolicy(
            new FixedRoutingTableProvider(new RoutingTableEntry("primary", "model-a"), new RoutingTableEntry("secondary", "model-b")),
            breakerGate,
            new FixedProviderRegistry(primary, secondary),
            new ThrowingKeyResolver(), new FixedSettingsStore(false), NullLogger<DefaultModelRoutingPolicy>.Instance);

        var route = await policy.ResolveAsync(BuildRequest());

        Assert.Same(secondary, route.Client);
        Assert.Equal("model-b", route.ModelId);
    }

    /// <summary>When every configured candidate is circuit-broken, resolution throws naming every provider id it tried, rather than silently returning a broken route.</summary>
    [Fact]
    public async Task ResolveAsync_EveryCandidateCircuitBroken_ThrowsNoAvailableLlmProviderException()
    {
        var primary = new FakeLlmProviderClient("primary");
        var secondary = new FakeLlmProviderClient("secondary");
        var breakerGate = new ConfigurableCircuitBreakerGate();
        breakerGate.MarkOpen("primary");
        breakerGate.MarkOpen("secondary");

        var policy = new DefaultModelRoutingPolicy(
            new FixedRoutingTableProvider(new RoutingTableEntry("primary", "model-a"), new RoutingTableEntry("secondary", "model-b")),
            breakerGate,
            new FixedProviderRegistry(primary, secondary),
            new ThrowingKeyResolver(), new FixedSettingsStore(false), NullLogger<DefaultModelRoutingPolicy>.Instance);

        var ex = await Assert.ThrowsAsync<NoAvailableLlmProviderException>(() => policy.ResolveAsync(BuildRequest()));
        Assert.Equal(new[] { "primary", "secondary" }, ex.AttemptedProviderIds);
    }

    /// <summary>A routing-table entry naming a provider id with no matching registered client is skipped, not treated as a hard failure, as long as a later candidate resolves.</summary>
    [Fact]
    public async Task ResolveAsync_CandidateNamedButNeverRegistered_IsSkipped()
    {
        var secondary = new FakeLlmProviderClient("secondary");

        var policy = new DefaultModelRoutingPolicy(
            new FixedRoutingTableProvider(new RoutingTableEntry("never-registered", "model-a"), new RoutingTableEntry("secondary", "model-b")),
            new ConfigurableCircuitBreakerGate(),
            new FixedProviderRegistry(secondary),
            new ThrowingKeyResolver(), new FixedSettingsStore(false), NullLogger<DefaultModelRoutingPolicy>.Instance);

        var route = await policy.ResolveAsync(BuildRequest());

        Assert.Same(secondary, route.Client);
    }
}
