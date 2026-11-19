// File: DatabaseTargetPolicyTests.cs
// The pure target and details rules (threat model R30, R31, R33, R34): operator allow-list deny by default, always-refused ranges, loopback only in
// Development, TLS policy by environment, shape rules for server, port and database, and the single-resolution rule (every resolved address must pass).

using System.Net;
using AgentPlatform.RelationalEngine.Domain;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Domain;

/// <summary>DatabaseTargetPolicy rules.</summary>
public sealed class DatabaseTargetPolicyTests
{
    private static DatabaseTargetPolicy Policy(string environment = "Production", params string[] servers) =>
        new(new RelationalEngineOptions { AllowedServers = servers.ToList(), PlatformEndpoints = new List<string> { "platformsql:1433" } }, environment);

    private static ConnectionDetails Details(string server, int port = 1433, string database = "Erp", EncryptMode encrypt = EncryptMode.Mandatory, bool trust = false) =>
        new(server, port, database, encrypt, trust, true);

    /// <summary>An empty allow-list means nothing is allowed (deny by default, E2).</summary>
    [Fact]
    public void EmptyAllowListRefusesEverything() =>
        Assert.Equal(RelationalErrorCodes.ServerNotAllowed, Policy().CheckDetails(Details("dbhost")));

    /// <summary>A listed host and the default port are accepted; names compare case-insensitively.</summary>
    [Theory]
    [InlineData("dbhost")]
    [InlineData("DBHOST")]
    public void ListedHostIsAllowed(string host) => Assert.Null(Policy("Production", "dbhost").CheckDetails(Details(host)));

    /// <summary>Metadata and link-local addresses are refused even when listed (R30).</summary>
    [Theory]
    [InlineData("169.254.169.254")]
    [InlineData("fe80::1")]
    [InlineData("fd00:ec2::254")]
    [InlineData("100.100.100.200")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    public void AlwaysRefusedAddresses_AreRefusedEvenWhenListed(string address) =>
        Assert.Equal(RelationalErrorCodes.AddressNotAllowed, Policy("Production", address).CheckDetails(Details(address)));

    /// <summary>A name that resolves to a metadata address is refused at connect even though the name is listed; one bad answer refuses the host (R30, R31).</summary>
    [Fact]
    public void ResolvedAddressesAreAllChecked()
    {
        var policy = Policy("Production", "dbhost");
        var details = Details("dbhost");

        Assert.Null(policy.CheckResolved(details, new[] { IPAddress.Parse("10.1.2.3") }));
        Assert.Equal(RelationalErrorCodes.AddressNotAllowed, policy.CheckResolved(details, new[] { IPAddress.Parse("10.1.2.3"), IPAddress.Parse("169.254.169.254") }));
        Assert.Equal(RelationalErrorCodes.AddressNotAllowed, policy.CheckResolved(details, new[] { IPAddress.Parse("::ffff:169.254.169.254") }));
        Assert.Equal(RelationalErrorCodes.DnsFailed, policy.CheckResolved(details, Array.Empty<IPAddress>()));
    }

    /// <summary>A host allowed only by CIDR range needs every resolved address inside it.</summary>
    [Fact]
    public void RangeAllowedHostNeedsAllAddressesInRange()
    {
        var policy = Policy("Production", "10.20.0.0/16", "dbhost2");
        var rangeHost = Details("10.20.5.6");

        Assert.Null(policy.CheckDetails(rangeHost));
        Assert.Equal(RelationalErrorCodes.ServerNotAllowed, policy.CheckDetails(Details("10.21.5.6")));
        Assert.Null(policy.CheckResolved(rangeHost, new[] { IPAddress.Parse("10.20.5.6") }));
        Assert.Equal(RelationalErrorCodes.ServerNotAllowed, policy.CheckResolved(Details("unlisted"), new[] { IPAddress.Parse("10.99.0.1") }));
    }

    /// <summary>Loopback is refused outside Development, even when listed, and allowed in Development when listed (R30).</summary>
    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    public void LoopbackOnlyInDevelopment(string host)
    {
        Assert.Equal(RelationalErrorCodes.AddressNotAllowed, Policy("Production", host).CheckDetails(Details(host)));
        Assert.Equal(RelationalErrorCodes.AddressNotAllowed, Policy("development", host).CheckDetails(Details(host)));
        Assert.Null(Policy("Development", host).CheckDetails(Details(host, encrypt: EncryptMode.Mandatory)));
    }

    /// <summary>Only the allow-listed ports are accepted; 1434 (SQL Browser) and anything unlisted is refused (R31).</summary>
    [Theory]
    [InlineData(1434)]
    [InlineData(22)]
    [InlineData(0)]
    [InlineData(70000)]
    public void PortsAreAllowListed(int port) => Assert.Equal(RelationalErrorCodes.ServerNotAllowed, Policy("Production", "dbhost").CheckDetails(Details("dbhost", port)));

    /// <summary>The platform's own database endpoint is refused whatever the list says (R30).</summary>
    [Fact]
    public void PlatformOwnEndpointIsRefused() =>
        Assert.Equal(RelationalErrorCodes.ServerNotAllowed, Policy("Production", "platformsql").CheckDetails(Details("platformsql")));

    /// <summary>Optional encryption and TrustServerCertificate are refused outside Development and allowed in it (R34).</summary>
    [Fact]
    public void TlsPolicyByEnvironment()
    {
        Assert.Equal(RelationalErrorCodes.TlsNotAllowed, Policy("Production", "dbhost").CheckDetails(Details("dbhost", encrypt: EncryptMode.Optional)));
        Assert.Equal(RelationalErrorCodes.TlsNotAllowed, Policy("Production", "dbhost").CheckDetails(Details("dbhost", trust: true)));
        Assert.Null(Policy("Production", "dbhost").CheckDetails(Details("dbhost", encrypt: EncryptMode.Strict)));
        Assert.Null(Policy("Development", "dbhost").CheckDetails(Details("dbhost", encrypt: EncryptMode.Optional, trust: true)));
        Assert.Equal(RelationalErrorCodes.TlsNotAllowed, Policy("Development", "dbhost").CheckDetails(Details("dbhost", encrypt: (EncryptMode)9)));
    }

    /// <summary>Connection-string keyword injection through the server or database text is refused by shape (R33).</summary>
    [Theory]
    [InlineData("h;Database=master")]
    [InlineData("h;Failover Partner=x")]
    [InlineData("admin:h")]
    [InlineData(@"np:\\h\pipe\sql")]
    [InlineData(@"(localdb)\x")]
    [InlineData("h,1433;Authentication=ActiveDirectoryManagedIdentity")]
    [InlineData("h h")]
    [InlineData("tcp:h")]
    [InlineData("")]
    [InlineData("-h")]
    public void ServerKeywordInjectionIsRefused(string server)
    {
        var all = Policy("Production", server, "h", "h;Database=master");

        Assert.NotNull(all.CheckDetails(Details(server)));
    }

    /// <summary>Hostile database names are refused by shape (R33).</summary>
    [Theory]
    [InlineData("a;b")]
    [InlineData("a]b")]
    [InlineData("a'b")]
    [InlineData("a\"b")]
    [InlineData("a\u0000b")]
    [InlineData("")]
    public void DatabaseNameShape(string database) => Assert.Equal(RelationalErrorCodes.ServerNotAllowed, Policy("Production", "dbhost").CheckDetails(Details("dbhost", database: database)));

    /// <summary>A named instance (host\instance) is accepted only in Development (R31, R33).</summary>
    [Fact]
    public void NamedInstanceOnlyInDevelopment()
    {
        Assert.NotNull(Policy("Production", "dbhost").CheckDetails(Details(@"dbhost\SRI")));
        Assert.Null(Policy("Development", "dbhost").CheckDetails(Details(@"dbhost\SRI")));
    }

    /// <summary>A hostile instance suffix is refused even in Development.</summary>
    [Fact]
    public void InstanceSuffixInjectionIsRefusedInDevelopment() =>
        Assert.NotNull(Policy("Development", "dbhost").CheckDetails(Details(@"dbhost\SRI;Database=master")));

    /// <summary>The configured ceilings can only be lowered (R19, R21, R23).</summary>
    [Fact]
    public void LimitsClampToPlatformMaxima()
    {
        Assert.Equal(30, RelationalLimits.ClampTimeoutSeconds(500));
        Assert.Equal(1, RelationalLimits.ClampTimeoutSeconds(0));
        Assert.Equal(15, RelationalLimits.ClampTimeoutSeconds(null));
        Assert.Equal(RelationalLimits.PlatformMaxBytes, RelationalLimits.ClampMaxBytes(long.MaxValue));
        Assert.Equal(32, RelationalLimits.ClampConcurrency(1000));
        Assert.Equal(4, RelationalLimits.ClampConcurrency(null));
        Assert.Equal(1000, RelationalLimits.HardCapRecords);
    }
}
