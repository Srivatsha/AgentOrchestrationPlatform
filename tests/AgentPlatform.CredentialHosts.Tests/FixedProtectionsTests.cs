// File: FixedProtectionsTests.cs
// The fixed protections (owner decision 2026-11-20; decision D3): cloud metadata and link-local addresses are refused in EVERY environment, loopback only when the environment name is
// exactly "Development", private and intranet addresses are allowed, an IPv4 smuggled inside an IPv6 form is judged as that IPv4, and the platform's own endpoints are recognised.
// There is no setting: the only inputs are the address and the environment flag.

using System.Net;
using AgentPlatform.CredentialHosts.Domain;
using Xunit;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>The shared fixed rules.</summary>
public sealed class FixedProtectionsTests
{
    /// <summary>Metadata, link-local, unspecified, multicast and broadcast addresses are refused in Development and everywhere else.</summary>
    /// <param name="address">The address text.</param>
    [Theory]
    [InlineData("169.254.169.254")]
    [InlineData("169.254.0.1")]
    [InlineData("100.100.100.200")]
    [InlineData("168.63.129.16")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("fe80::1")]
    [InlineData("fd00:ec2::254")]
    [InlineData("::")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("64:ff9b::a9fe:a9fe")]
    [InlineData("2002:a9fe:a9fe::1")]
    [InlineData("::ffff:0:169.254.169.254")] // SE-D06: IPv4-translated
    [InlineData("::ffff:0:a9fe:a9fe")]
    [InlineData("64:ff9b:1::169.254.169.254")] // SE-D06: local-use NAT64, /96 layout
    [InlineData("64:ff9b:1:a9fe:a9:fe00::")] // SE-D06: local-use NAT64, /48 layout (bytes 6, 7, 9, 10)
    [InlineData("64:ff9b:1::")]
    public void AlwaysRefused_InEveryEnvironment(string address)
    {
        var ip = IPAddress.Parse(address);
        Assert.NotNull(FixedDestinationProtections.CheckAddress(ip, isDevelopment: true));
        Assert.NotNull(FixedDestinationProtections.CheckAddress(ip, isDevelopment: false));
    }

    /// <summary>Loopback is allowed in Development only, in every spelling.</summary>
    /// <param name="address">The address text.</param>
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.1.2.3")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:0:127.0.0.1")] // SE-D06
    [InlineData("64:ff9b:1::127.0.0.1")] // SE-D06
    public void Loopback_OnlyInDevelopment(string address)
    {
        var ip = IPAddress.Parse(address);
        Assert.Null(FixedDestinationProtections.CheckAddress(ip, isDevelopment: true));
        Assert.NotNull(FixedDestinationProtections.CheckAddress(ip, isDevelopment: false));
    }

    /// <summary>Private and intranet addresses and public addresses are allowed everywhere.</summary>
    /// <param name="address">The address text.</param>
    [Theory]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.5.5")]
    [InlineData("192.168.1.10")]
    [InlineData("100.64.0.9")]
    [InlineData("fc00::1")]
    [InlineData("203.0.113.9")]
    [InlineData("93.184.216.34")]
    [InlineData("::ffff:0:93.184.216.34")] // SE-D06: a translated public address is judged as that address
    [InlineData("64:ff9b:1::93.184.216.34")] // SE-D06: a local-use NAT64 /96 public address is not refused for an impossible layout
    [InlineData("64:ff9b:1:5db8:d8:2200::")] // SE-D06: the same public address in the /48 layout
    public void PrivateAndPublic_Allowed(string address)
    {
        var ip = IPAddress.Parse(address);
        Assert.Null(FixedDestinationProtections.CheckAddress(ip, isDevelopment: true));
        Assert.Null(FixedDestinationProtections.CheckAddress(ip, isDevelopment: false));
    }

    /// <summary>Name level: metadata names are always refused, loopback names only outside Development; ordinary and single-label names are allowed.</summary>
    [Fact]
    public void Names()
    {
        Assert.NotNull(FixedDestinationProtections.CheckHostName("metadata.google.internal", true));
        Assert.NotNull(FixedDestinationProtections.CheckHostName("169.254.169.254", true));
        Assert.Null(FixedDestinationProtections.CheckHostName("localhost", true));
        Assert.NotNull(FixedDestinationProtections.CheckHostName("localhost", false));
        Assert.NotNull(FixedDestinationProtections.CheckHostName("LOCALHOST.", false));
        Assert.Null(FixedDestinationProtections.CheckHostName("sql01", false));
        Assert.Null(FixedDestinationProtections.CheckHostName("erp.corp.example.com", false));
        Assert.NotNull(FixedDestinationProtections.CheckHostName("", false));
    }

    /// <summary>Resolved answers: one refused address refuses the host (a rebinding answer set cannot hide), and an empty answer is refused.</summary>
    [Fact]
    public void Resolved_OneBadAnswerRefusesAll()
    {
        Assert.Null(FixedDestinationProtections.CheckResolved(new[] { IPAddress.Parse("10.0.0.5"), IPAddress.Parse("10.0.0.6") }, false));
        Assert.NotNull(FixedDestinationProtections.CheckResolved(new[] { IPAddress.Parse("10.0.0.5"), IPAddress.Parse("169.254.169.254") }, false));
        Assert.NotNull(FixedDestinationProtections.CheckResolved(new[] { IPAddress.Parse("10.0.0.5"), IPAddress.Parse("127.0.0.1") }, false));
        Assert.Null(FixedDestinationProtections.CheckResolved(new[] { IPAddress.Parse("10.0.0.5"), IPAddress.Parse("127.0.0.1") }, true));
        Assert.NotNull(FixedDestinationProtections.CheckResolved(Array.Empty<IPAddress>(), true));
    }

    /// <summary>Only the exact environment name Development counts (ordinal, case-sensitive); a setting cannot change it.</summary>
    [Theory]
    [InlineData("Development", true)]
    [InlineData("development", false)]
    [InlineData("Production", false)]
    [InlineData("Staging", false)]
    [InlineData("Test", false)]
    [InlineData(null, false)]
    public void DevelopmentIsExact(string? name, bool expected) => Assert.Equal(expected, FixedDestinationProtections.IsDevelopment(name));

    /// <summary>The platform's own endpoints are matched by host and port, a loopback endpoint in every loopback spelling, and a host without a port on every port.</summary>
    [Fact]
    public void PlatformEndpoints()
    {
        var set = new PlatformEndpointSet(new[] { "localhost:5000", "broker.internal:8443", "sqlhost" });
        Assert.True(set.IsPlatformEndpoint("localhost", 5000));
        Assert.True(set.IsPlatformEndpoint("127.0.0.1", 5000));
        Assert.True(set.IsPlatformEndpoint("[::1]", 5000));
        Assert.False(set.IsPlatformEndpoint("localhost", 5001));
        Assert.True(set.IsPlatformEndpoint("BROKER.internal", 8443));
        Assert.False(set.IsPlatformEndpoint("broker.internal", 9000));
        Assert.True(set.IsPlatformEndpoint("sqlhost", 1433));
        Assert.True(set.IsPlatformEndpoint("sqlhost", 6633));
        Assert.False(set.IsPlatformEndpoint("other", 1433));
    }

    /// <summary>The set is derived from the platform's own configuration: connection strings, Platform API and Broker addresses and listen URLs.</summary>
    [Fact]
    public void PlatformEndpoints_AreDerivedFromSettings()
    {
        var set = PlatformEndpointSet.FromSettings(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Gateway"] = "Server=tcp:db.corp.example,1434;Database=P;Trusted_Connection=True;",
            ["ConnectionStrings:Other"] = "Server=.\\SRI;Database=P;Trusted_Connection=True;",
            ["PlatformApi:BaseAddress"] = "http://localhost:5000",
            ["CredentialBrokerBaseAddress"] = "https://broker.corp.example:8443",
            ["Kestrel:Endpoints:Http:Url"] = "http://*:5055",
            ["Unrelated:Key"] = "http://elsewhere.example:1",
        });
        Assert.True(set.IsPlatformEndpoint("db.corp.example", 1434));
        Assert.False(set.IsPlatformEndpoint("db.corp.example", 1433));
        Assert.True(set.IsPlatformEndpoint(".", 1433));
        Assert.True(set.IsPlatformEndpoint("localhost", 5000));
        Assert.True(set.IsPlatformEndpoint("broker.corp.example", 8443));
        Assert.True(set.IsPlatformEndpoint("127.0.0.1", 5055));
        Assert.False(set.IsPlatformEndpoint("elsewhere.example", 1));
        Assert.Equal(new[] { 5055 }, set.WildcardListenPorts);
        Assert.DoesNotContain(set.NamesToResolve, n => n.Host == ".");
    }

    /// <summary>SE-D05: an IP-literal endpoint is matched by address at once (any spelling of the address, IPv4-mapped included), on its port only; a loopback-spelled endpoint matches every loopback address on its port.</summary>
    [Fact]
    public void PlatformAddresses_LiteralEndpoints()
    {
        var set = new PlatformEndpointSet(new[] { "10.20.30.40:5000", "[fd00::5]:8443", "localhost:5001" });
        Assert.True(set.IsPlatformAddress(IPAddress.Parse("10.20.30.40"), 5000));
        Assert.True(set.IsPlatformAddress(IPAddress.Parse("::ffff:10.20.30.40"), 5000));
        Assert.False(set.IsPlatformAddress(IPAddress.Parse("10.20.30.40"), 5002));
        Assert.True(set.IsPlatformAddress(IPAddress.Parse("fd00::5"), 8443));
        Assert.True(set.IsPlatformAddress(IPAddress.Parse("127.0.0.7"), 5001));
        Assert.True(set.IsPlatformAddress(IPAddress.Parse("::1"), 5001));
        Assert.False(set.IsPlatformAddress(IPAddress.Parse("10.9.9.9"), 5000));
    }

    /// <summary>SE-D05: an ALIAS (another name, or the bare address) of a named platform endpoint is matched once the refresher published the name's addresses; a name without a port matches every port.</summary>
    [Fact]
    public void PlatformAddresses_ResolvedNames()
    {
        var set = new PlatformEndpointSet(new[] { "platform-api.corp.example:5000", "sqlhost" });
        Assert.False(set.IsPlatformAddress(IPAddress.Parse("10.1.1.1"), 5000));

        set.UpdateResolvedAddresses(new (IPAddress, int?)[] { (IPAddress.Parse("10.1.1.1"), 5000), (IPAddress.Parse("10.2.2.2"), null) });

        Assert.True(set.IsPlatformAddress(IPAddress.Parse("10.1.1.1"), 5000));
        Assert.False(set.IsPlatformAddress(IPAddress.Parse("10.1.1.1"), 5001));
        Assert.True(set.IsPlatformAddress(IPAddress.Parse("10.2.2.2"), 1433));
        Assert.True(set.IsPlatformAddress(IPAddress.Parse("10.2.2.2"), 6633));
        Assert.Equal(2, set.NamesToResolve.Count);
    }

    /// <summary>SE-D11: an IPv6 form carrying a platform endpoint's IPv4 address (NAT64 64:ff9b::/96, local-use NAT64, IPv4-compatible) matches it on its port; another port or another embedded address does not.</summary>
    [Fact]
    public void PlatformAddresses_EmbeddedIpv4Forms()
    {
        var set = new PlatformEndpointSet(new[] { "10.0.0.5:5000" });
        Assert.True(set.IsPlatformAddress(IPAddress.Parse("64:ff9b::a00:5"), 5000));
        Assert.True(set.IsPlatformAddress(IPAddress.Parse("64:ff9b:1::a00:5"), 5000));
        Assert.True(set.IsPlatformAddress(IPAddress.Parse("::10.0.0.5"), 5000));
        Assert.False(set.IsPlatformAddress(IPAddress.Parse("64:ff9b::a00:5"), 5001));
        Assert.False(set.IsPlatformAddress(IPAddress.Parse("64:ff9b::a00:6"), 5000));
    }
}
