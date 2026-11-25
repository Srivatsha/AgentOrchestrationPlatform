// File: DatabaseTargetPolicyTests.cs
// The pure target and details rules (threat model R30, R31, R33, R34) after the owner decision of 2026-11-20 (no operator server or port lists): the always-refused ranges, loopback only
// in Development, private and intranet servers allowed, the platform's own endpoints refused, TLS policy by environment, shape rules for server, port and database, and the
// single-resolution rule (every resolved address must pass). There is no setting that changes any of these answers.

using System.Net;
using AgentPlatform.RelationalEngine.Domain;
using Xunit;
using AgentPlatform.RelationalEngine.Application.Validation;

namespace AgentPlatform.RelationalEngine.Tests.Domain;

/// <summary>DatabaseTargetPolicy rules.</summary>
public sealed class DatabaseTargetPolicyTests
{
    private static DatabaseTargetPolicy Policy(string environment = "Production") =>
        new(new RelationalEngineOptions { PlatformEndpoints = new List<string> { "platformsql:1433" } }, environment);

    private static ConnectionDetails Details(string server, int port = 1433, string database = "Erp", EncryptMode encrypt = EncryptMode.Mandatory, bool trust = false) =>
        new(server, port, database, encrypt, trust, true);

    /// <summary>There is no list: an ordinary, private or intranet server and any valid port are accepted in every environment.</summary>
    [Theory]
    [InlineData("dbhost", 1433)]
    [InlineData("DBHOST", 14330)]
    [InlineData("erp-sql.corp.example.com", 1433)]
    [InlineData("10.20.5.6", 1433)]
    [InlineData("192.168.1.10", 6633)]
    [InlineData("203.0.113.9", 1433)]
    public void AnyOrdinaryServerIsAccepted(string host, int port)
    {
        Assert.Null(Policy("Production").CheckDetails(Details(host, port)));
        Assert.Null(Policy("Development").CheckDetails(Details(host, port)));
    }

    /// <summary>Metadata and link-local addresses are refused in every environment (R30).</summary>
    [Theory]
    [InlineData("169.254.169.254")]
    [InlineData("fe80::1")]
    [InlineData("fd00:ec2::254")]
    [InlineData("100.100.100.200")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    public void AlwaysRefusedAddresses_AreRefusedInEveryEnvironment(string address)
    {
        Assert.Equal(RelationalErrorCodes.AddressNotAllowed, Policy("Production").CheckDetails(Details(address)));
        Assert.Equal(RelationalErrorCodes.AddressNotAllowed, Policy("Development").CheckDetails(Details(address)));
    }

    /// <summary>A name that resolves to a metadata address is refused at connect; one bad answer refuses the host (R30, R31); private answers pass.</summary>
    [Fact]
    public void ResolvedAddressesAreAllChecked()
    {
        var policy = Policy("Production");
        var details = Details("dbhost");

        Assert.Null(policy.CheckResolved(details, new[] { IPAddress.Parse("10.1.2.3") }));
        Assert.Equal(RelationalErrorCodes.AddressNotAllowed, policy.CheckResolved(details, new[] { IPAddress.Parse("10.1.2.3"), IPAddress.Parse("169.254.169.254") }));
        Assert.Equal(RelationalErrorCodes.AddressNotAllowed, policy.CheckResolved(details, new[] { IPAddress.Parse("::ffff:169.254.169.254") }));
        Assert.Equal(RelationalErrorCodes.AddressNotAllowed, policy.CheckResolved(details, new[] { IPAddress.Parse("10.1.2.3"), IPAddress.Parse("127.0.0.1") }));
        Assert.Equal(RelationalErrorCodes.DnsFailed, policy.CheckResolved(details, Array.Empty<IPAddress>()));
        Assert.Null(Policy("Development").CheckResolved(details, new[] { IPAddress.Parse("127.0.0.1"), IPAddress.Parse("::1") }));
    }

    /// <summary>Loopback is refused outside exactly Development and allowed in it (R30, D3): names and literals.</summary>
    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    public void LoopbackOnlyInDevelopment(string host)
    {
        Assert.Equal(RelationalErrorCodes.AddressNotAllowed, Policy("Production").CheckDetails(Details(host)));
        Assert.Equal(RelationalErrorCodes.AddressNotAllowed, Policy("Staging").CheckDetails(Details(host)));
        Assert.Equal(RelationalErrorCodes.AddressNotAllowed, Policy("development").CheckDetails(Details(host)));
        Assert.Null(Policy("Development").CheckDetails(Details(host, encrypt: EncryptMode.Mandatory)));
    }

    /// <summary>The owner's path: a local SQL Server on localhost, port 1433, named instance, in Development, with no list and no setting.</summary>
    [Fact]
    public void LocalhostSriInstance_OnPort1433_InDevelopment() =>
        Assert.Null(Policy("Development").CheckDetails(Details(@"localhost\SRI", 1433)));

    /// <summary>Ports outside 1 to 65535 are refused by shape; every valid port is accepted (there is no port list).</summary>
    /// <param name="port">The port.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(70000)]
    [InlineData(-1)]
    public void PortShape(int port) => Assert.Equal(RelationalErrorCodes.ServerNotAllowed, Policy("Production").CheckDetails(Details("dbhost", port)));

    /// <summary>The platform's own database endpoint is refused (R30), by host and port; the same host on another port is not the platform's endpoint.</summary>
    [Fact]
    public void PlatformOwnEndpointIsRefused()
    {
        Assert.Equal(RelationalErrorCodes.ServerNotAllowed, Policy("Production").CheckDetails(Details("platformsql")));
        Assert.Null(Policy("Production").CheckDetails(Details("platformsql", 14330)));
    }

    /// <summary>Optional encryption and TrustServerCertificate are refused outside Development and allowed in it (R34).</summary>
    [Fact]
    public void TlsPolicyByEnvironment()
    {
        Assert.Equal(RelationalErrorCodes.TlsNotAllowed, Policy("Production").CheckDetails(Details("dbhost", encrypt: EncryptMode.Optional)));
        Assert.Equal(RelationalErrorCodes.TlsNotAllowed, Policy("Production").CheckDetails(Details("dbhost", trust: true)));
        Assert.Null(Policy("Production").CheckDetails(Details("dbhost", encrypt: EncryptMode.Strict)));
        Assert.Null(Policy("Development").CheckDetails(Details("dbhost", encrypt: EncryptMode.Optional, trust: true)));
        Assert.Equal(RelationalErrorCodes.TlsNotAllowed, Policy("Development").CheckDetails(Details("dbhost", encrypt: (EncryptMode)9)));
    }

    /// <summary>Connection-string keyword injection through the server or database text is refused by shape (R33).</summary>
    /// <param name="server">The hostile server text.</param>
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
    public void ServerKeywordInjectionIsRefused(string server) => Assert.NotNull(Policy("Production").CheckDetails(Details(server)));

    /// <summary>Hostile database names are refused by shape (R33).</summary>
    /// <param name="database">The hostile database name.</param>
    [Theory]
    [InlineData("a;b")]
    [InlineData("a]b")]
    [InlineData("a'b")]
    [InlineData("a\"b")]
    [InlineData("a\u0000b")]
    [InlineData("")]
    public void DatabaseNameShape(string database) => Assert.Equal(RelationalErrorCodes.ServerNotAllowed, Policy("Production").CheckDetails(Details("dbhost", database: database)));

    /// <summary>A named instance (host\instance) is accepted only in Development (R31, R33).</summary>
    [Fact]
    public void NamedInstanceOnlyInDevelopment()
    {
        Assert.NotNull(Policy("Production").CheckDetails(Details(@"dbhost\SRI")));
        Assert.Null(Policy("Development").CheckDetails(Details(@"dbhost\SRI")));
    }

    /// <summary>A hostile instance suffix is refused even in Development.</summary>
    [Fact]
    public void InstanceSuffixInjectionIsRefusedInDevelopment() =>
        Assert.NotNull(Policy("Development").CheckDetails(Details(@"dbhost\SRI;Database=master")));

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
