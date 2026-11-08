// File: AgentCatalogRegistrationTests.cs
// Unit tests for the composition-root registration: the configured model aliases REPLACE the defaults
// (the configuration binder would otherwise append to a default array), unset values keep their
// defaults, and every spec interface is registered. No database is touched.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Infrastructure.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.AgentCatalog.Tests.Unit;

/// <summary>Registration and configuration binding tests; see the file header.</summary>
public sealed class AgentCatalogRegistrationTests
{
    /// <summary>Registers the catalog over in-memory settings and returns the bound limits instance.</summary>
    /// <param name="settings">Configuration key/value pairs, e.g. <c>AgentCatalog:MaxIterationsLimit</c>.</param>
    /// <returns>The registered <see cref="AgentCatalogLimits"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Build a configuration from the settings.
    /// 2. Call AddAgentCatalog on a fresh service collection.
    /// 3. Read back the limits singleton instance without building a provider.
    /// </remarks>
    private static AgentCatalogLimits LimitsFrom(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddAgentCatalog("Server=unused", configuration);
        return (AgentCatalogLimits)services.Single(d => d.ServiceType == typeof(AgentCatalogLimits)).ImplementationInstance!;
    }

    /// <summary>With no configuration the documented defaults apply.</summary>
    [Fact]
    public void NoConfiguration_UsesDefaults()
    {
        var limits = LimitsFrom(new Dictionary<string, string?>());
        Assert.Equal(new[] { "standard", "high-accuracy" }, limits.ModelAliases);
        Assert.Equal(50, limits.MaxIterationsLimit);
    }

    /// <summary>A configured alias list replaces the defaults exactly, and other limits override individually.</summary>
    [Fact]
    public void ConfiguredAliases_ReplaceDefaults_AndLimitsOverride()
    {
        var limits = LimitsFrom(new Dictionary<string, string?>
        {
            ["AgentCatalog:ModelAliases:0"] = "fast",
            ["AgentCatalog:ModelAliases:1"] = "deep",
            ["AgentCatalog:MaxIterationsLimit"] = "7",
        });
        Assert.Equal(new[] { "fast", "deep" }, limits.ModelAliases);
        Assert.Equal(7, limits.MaxIterationsLimit);
        Assert.Equal(200_000, limits.MaxContextTokensLimit);
    }

    /// <summary>All four section 21 contracts are registered, and the host-owned ports are not (so a host cannot forget them silently).</summary>
    [Fact]
    public void RegistersTheFourSpecContracts_AndLeavesHostOwnedPortsToTheHost()
    {
        var services = new ServiceCollection();
        services.AddAgentCatalog("Server=unused", new ConfigurationBuilder().Build());

        foreach (var contract in new[] { typeof(IAgentCatalogReader), typeof(IAgentCatalogWriter), typeof(IToolCatalogReader), typeof(IToolCatalogWriter) })
        {
            Assert.Contains(services, d => d.ServiceType == contract);
        }

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IPermissionChecker));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IProjectValidator));
    }
}
