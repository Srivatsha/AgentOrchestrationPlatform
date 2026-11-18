// File: HttpEngineResilienceTests.cs
// Proves the rate-limit windows of HttpEngineResilience: a call refused by the platform-wide per-host ceiling does not use a slot of the
// calling tenant's window (revision fix for the review note on TryAcquire), while ordinary acquisition still counts.

using AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;
using AgentPlatform.AgentToolkit.Infrastructure.Options;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.ExternalServices;

/// <summary>Tests of the HTTP engine's sliding-window rate limits.</summary>
public sealed class HttpEngineResilienceTests
{
    /// <summary>Fills the platform-wide ceiling of one host using enough tenants, then returns the resilience state.</summary>
    /// <returns>The resilience state with the ceiling of host "h:443" full.</returns>
    private static HttpEngineResilience FullCeiling()
    {
        var resilience = new HttpEngineResilience(Options.Create(new AgentToolkitOptions()));
        var tenants = HttpEngineResilience.PlatformWideRequestsPerMinute / HttpEngineResilience.PlatformRequestsPerMinute;
        for (var t = 0; t < tenants; t++)
        {
            for (var i = 0; i < HttpEngineResilience.PlatformRequestsPerMinute; i++)
            {
                Assert.True(resilience.TryAcquire("tenant-" + t, "h:443", HttpEngineResilience.PlatformRequestsPerMinute));
            }
        }

        return resilience;
    }

    /// <summary>A call refused by the platform-wide ceiling leaves the tenant's own window untouched.</summary>
    [Fact]
    public void CeilingRefusal_DoesNotUseTheTenantSlot()
    {
        var resilience = FullCeiling();

        Assert.False(resilience.TryAcquire("latecomer", "h:443", 5));
        Assert.False(resilience.TryAcquire("latecomer", "h:443", 5));

        Assert.Equal(0, resilience.TenantSlotCount("latecomer", "h:443"));
    }

    /// <summary>A call the tenant's own limit refuses is refused, and an accepted call uses exactly one tenant slot.</summary>
    [Fact]
    public void AcceptedCall_UsesOneTenantSlot_AndTenantLimitRefuses()
    {
        var resilience = new HttpEngineResilience(Options.Create(new AgentToolkitOptions()));

        Assert.True(resilience.TryAcquire("a", "h:443", 2));
        Assert.True(resilience.TryAcquire("a", "h:443", 2));
        Assert.False(resilience.TryAcquire("a", "h:443", 2));

        Assert.Equal(2, resilience.TenantSlotCount("a", "h:443"));
    }
}
