// File: ConnectorEgressPolicyEnvironmentTests.cs
// CC-F11 (build-connector-credentials): configuration may enable plain http for connector calls (and so for credential delivery) only in Development and
// Test. A staging or custom-named environment, and Production, ignore Connectors:AllowInsecureHttp, so a credential is never sent over http there.

using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Infrastructure.Security;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests;

/// <summary>The egress policy's environment rule.</summary>
public sealed class ConnectorEgressPolicyEnvironmentTests
{
    private static IConfiguration Settings() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Connectors:AllowInsecureHttp"] = "true" }).Build();

    /// <summary>Only Development and Test honour the flag.</summary>
    [Theory]
    [InlineData("Development", true)]
    [InlineData("Test", true)]
    [InlineData("development", true)]
    [InlineData("Production", false)]
    [InlineData("Staging", false)]
    [InlineData("UAT", false)]
    [InlineData("", false)]
    public void PlainHttp_IsHonouredOnlyInDevelopmentAndTest(string environment, bool allowed)
    {
        var policy = ConnectorEgressPolicy.Build(Settings(), environment);
        Assert.Equal(allowed, policy.AllowInsecureHttp);
        Assert.Equal(allowed, BaseUrlPolicy.IsHttpTolerated(environment));
        Assert.Equal(allowed, policy.AllowInsecureHttp);
    }

    /// <summary>Loopback is allowed only when the environment name is exactly Development (D3); the retired list keys change nothing.</summary>
    /// <param name="environment">The environment name.</param>
    /// <param name="development">Whether loopback is allowed.</param>
    [Theory]
    [InlineData("Development", true)]
    [InlineData("development", false)]
    [InlineData("Test", false)]
    [InlineData("Production", false)]
    public void Loopback_IsAllowedOnlyInDevelopment_AndRetiredKeysChangeNothing(string environment, bool development)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AgentToolkit:AllowedHosts:0"] = "api.example.test",
            ["Connectors:AllowedPorts:0"] = "8443",
        }).Build();

        var policy = ConnectorEgressPolicy.Build(configuration, environment);

        Assert.Equal(development, policy.IsDevelopment);
        Assert.Null(BaseUrlRule.Check("https://api.other.test:9443/", policy));
        Assert.Equal(development ? null : "BASE_URL_PRIVATE_ADDRESS", BaseUrlRule.Check("https://localhost/", policy)?.Code);
    }
}
