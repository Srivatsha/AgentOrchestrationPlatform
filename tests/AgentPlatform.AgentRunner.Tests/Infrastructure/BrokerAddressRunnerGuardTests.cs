// File: BrokerAddressRunnerGuardTests.cs
// The Runner composition applies the Credential Broker transport guard (build-connector-credentials, CC-F01): outside Development and Test
// AddAgentRunnerInfrastructureCore refuses a CredentialBrokerBaseAddress that is not https unless the host is loopback, so the Runner never sends a Broker
// token or receives a leased secret in clear across a network.

using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

/// <summary>The Runner's Broker address guard.</summary>
public sealed class BrokerAddressRunnerGuardTests
{
    private static IConfiguration Settings(string address) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["CredentialBrokerBaseAddress"] = address,
        ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString(),
    }).Build();

    /// <summary>http to a non-loopback host is refused in Production and Staging; https and loopback http are accepted; Development accepts anything.</summary>
    [Fact]
    public void TheRunnerComposition_RefusesAPlainNonLoopbackBroker_OutsideDevelopment()
    {
        var failure = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddAgentRunnerInfrastructureCore(Settings("http://broker.internal:8443"), "Production"));
        Assert.Contains("CredentialBrokerBaseAddress", failure.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddAgentRunnerInfrastructureCore(Settings("http://10.0.0.5:8443"), "Staging"));

        _ = new ServiceCollection().AddAgentRunnerInfrastructureCore(Settings("https://broker.internal:8443"), "Production");
        _ = new ServiceCollection().AddAgentRunnerInfrastructureCore(Settings("http://localhost:8443"), "Production");
        _ = new ServiceCollection().AddAgentRunnerInfrastructureCore(Settings("http://broker.internal:8443"), "Development");
    }
}
