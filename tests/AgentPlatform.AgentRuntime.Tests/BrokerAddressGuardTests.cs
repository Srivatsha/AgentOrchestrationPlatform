// File: BrokerAddressGuardTests.cs
// Tests of the Credential Broker transport guard shared by the Agent Runtime and the Runner (build-connector-credentials, CC-F01). A lease response carries the
// secret and every request a replayable Broker token, so outside Development and Test the configured Broker address must be https (loopback http excepted).
// Covered: a valid https address, loopback http, http to a non-loopback host refused outside Development and Test and allowed in them, credentials in the
// URL and relative addresses refused everywhere, and the guard wired into AddAgentRuntime's composition.

namespace AgentPlatform.AgentRuntime.Tests;

using AgentPlatform.AgentRuntime.Application.Options;
using AgentPlatform.AgentRuntime.Infrastructure.DependencyInjection;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

/// <summary>The Broker address guard.</summary>
public sealed class BrokerAddressGuardTests
{
    /// <summary>https to any host, and plain http to loopback, pass in every environment.</summary>
    [Theory]
    [InlineData("https://broker.internal:8443", "Production")]
    [InlineData("https://broker.internal:8443/", "Staging")]
    [InlineData("http://localhost:8443", "Production")]
    [InlineData("http://127.0.0.1:8443", "Production")]
    [InlineData("http://[::1]:8443", "Staging")]
    public void SecureOrLoopbackAddresses_AreAccepted(string address, string environment)
    {
        Assert.Equal(new Uri(address), BrokerAddressGuard.Require(address, environment, "CredentialBrokerBaseAddress"));
    }

    /// <summary>Plain http to a non-loopback host is refused outside Development and Test.</summary>
    [Theory]
    [InlineData("http://broker.internal:8443", "Production")]
    [InlineData("http://10.0.0.5:8443", "Staging")]
    [InlineData("http://broker.internal:8443", "")]
    [InlineData("http://[2001:db8::1]:8443", "Production")]
    public void PlainHttpToANonLoopbackHost_IsRefusedOutsideDevelopment(string address, string environment)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => BrokerAddressGuard.Require(address, environment, "CredentialBrokerBaseAddress"));
        Assert.Contains("https", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("broker.internal", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>Development and Test allow plain http to any host.</summary>
    [Theory]
    [InlineData("Development")]
    [InlineData("Test")]
    [InlineData("development")]
    public void PlainHttpToAnyHost_IsAllowedInDevelopmentAndTest(string environment)
    {
        Assert.Equal(new Uri("http://broker.internal:8443"), BrokerAddressGuard.Require("http://broker.internal:8443", environment, "CredentialBrokerBaseAddress"));
    }

    /// <summary>Relative addresses, other schemes, blank text and credentials in the URL are refused in every environment.</summary>
    [Theory]
    [InlineData("broker:8443", "Development")]
    [InlineData("ftp://broker.internal", "Development")]
    [InlineData("", "Development")]
    [InlineData("https://user:pass@broker.internal", "Development")]
    [InlineData("https://user:pass@broker.internal", "Production")]
    public void MalformedAddresses_AreRefusedEverywhere(string address, string environment)
    {
        Assert.Throws<InvalidOperationException>(() => BrokerAddressGuard.Require(address, environment, "CredentialBrokerBaseAddress"));
    }

    private static IConfiguration Settings(string address) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["CredentialBrokerBaseAddress"] = address }).Build();

    /// <summary>AddAgentRuntime stops at composition on a non-https non-loopback Broker address outside Development, and accepts it in Development.</summary>
    [Fact]
    public void AddAgentRuntime_AppliesTheGuard()
    {
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddAgentRuntime(Settings("http://broker.internal:8443"), "Production"));
        _ = new ServiceCollection().AddAgentRuntime(Settings("https://broker.internal:8443"), "Production");
        _ = new ServiceCollection().AddAgentRuntime(Settings("http://broker.internal:8443"), "Development");
        _ = new ServiceCollection().AddAgentRuntime(Settings("http://localhost:8443"), "Production");
    }
}
