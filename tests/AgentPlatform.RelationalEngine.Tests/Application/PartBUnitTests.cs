// File: PartBUnitTests.cs
// Unit proofs of build-connection-wizard part B that need no database (threat model connection-wizard.md section 6): W32 (a login is bound to the server it was leased for), W33 (a password never
// enters a connection string), W35 (the platform identity comparer), W36 (system objects are refused by the shared rule, the manifest parser and the introspection proposal), W37 (error 8649 maps to
// DB_QUERY_TOO_EXPENSIVE; the cost limit resolution), W34 (the platform composition registers no integrated source by default is proven in the Runner suite) and the DatabaseServerKey comparison value.

using System.Net;
using System.Text.Json;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.SqlServer;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Application;

/// <summary>Part B proofs that need no database.</summary>
public sealed class PartBUnitTests
{
    private static readonly IReadOnlySet<string> SqlServer = new HashSet<string> { "SqlServer" };

    private static PlatformDatabaseIdentity Identity(string machine = "M1", string instance = "SRI", Guid? guid = null, Guid? group = null, string database = "Customer") =>
        new(machine, instance, guid ?? Guid.NewGuid(), group, database);

    /// <summary>W35: the comparer refuses a target with the platform's database GUID, with its availability-group id, and with its machine and instance (outside Development always; inside only for a platform database name).</summary>
    [Theory]
    [InlineData("same-guid", false, true)]
    [InlineData("same-group", false, true)]
    [InlineData("same-instance-production", false, true)]
    [InlineData("same-instance-development-other-name", true, false)]
    [InlineData("same-instance-development-platform-name", true, true)]
    [InlineData("other-instance", false, false)]
    public void PlatformIdentityGuardTests_Comparer(string scenario, bool development, bool refused)
    {
        var platformGuid = Guid.NewGuid();
        var platformGroup = Guid.NewGuid();
        var platform = new PlatformFingerprint(new[] { Identity("M1", "SRI", platformGuid, platformGroup, "AgentPlatformX") });
        var target = scenario switch
        {
            "same-guid" => Identity("OTHER", "OTHER", platformGuid),
            "same-group" => Identity("OTHER", "OTHER", Guid.NewGuid(), platformGroup),
            "same-instance-production" or "same-instance-development-other-name" => Identity("m1", "sri", database: "Customer"),
            "same-instance-development-platform-name" => Identity("M1", "SRI", database: "agentplatformx"),
            _ => Identity("M2", "SRI"),
        };

        var code = PlatformIdentityGuard.Evaluate(target, platform, development);

        Assert.Equal(refused ? RelationalErrorCodes.TargetIsPlatform : null, code);
    }

    /// <summary>W35: a platform database with no availability group never matches a target that has none, and the empty fingerprint refuses nothing.</summary>
    [Fact]
    public void PlatformIdentityGuardTests_NullGroupsAndEmptyFingerprintNeverMatch()
    {
        Assert.Null(PlatformIdentityGuard.Evaluate(Identity(group: null), new PlatformFingerprint(new[] { Identity("OTHER", "OTHER", group: null) }), false));
        Assert.Null(PlatformIdentityGuard.Evaluate(Identity(), new PlatformFingerprint(Array.Empty<PlatformDatabaseIdentity>()), false));
    }

    /// <summary>W36: the shared rule refuses sys, INFORMATION_SCHEMA, sys* and spt_* objects and padded or non-ASCII identifiers.</summary>
    [Theory]
    [InlineData("sys", "objects", SystemObjectVerdict.ObjectNotAllowed)]
    [InlineData("SYS", "tables", SystemObjectVerdict.ObjectNotAllowed)]
    [InlineData("INFORMATION_SCHEMA", "TABLES", SystemObjectVerdict.ObjectNotAllowed)]
    [InlineData("dbo", "sysobjects", SystemObjectVerdict.ObjectNotAllowed)]
    [InlineData("dbo", "spt_values", SystemObjectVerdict.ObjectNotAllowed)]
    [InlineData("sys ", "objects", SystemObjectVerdict.IdentifierInvalid)]
    [InlineData(" sys", "objects", SystemObjectVerdict.IdentifierInvalid)]
    [InlineData("ｓｙｓ", "objects", SystemObjectVerdict.IdentifierInvalid)]
    [InlineData("dbo", "PurchaseOrders", SystemObjectVerdict.Allowed)]
    public void SystemObjectRule_Verdicts(string schema, string name, SystemObjectVerdict expected) => Assert.Equal(expected, SystemObjectRule.Check(schema, name));

    /// <summary>W36: a readTable or describeSchema that names a system object, or pads it, is refused by the manifest parser with its stable code.</summary>
    [Theory]
    [InlineData("sys", "objects", "OBJECT_NOT_ALLOWED")]
    [InlineData("SYS", "tables", "OBJECT_NOT_ALLOWED")]
    [InlineData("sys ", "objects", "IDENTIFIER_INVALID")]
    [InlineData("dbo", "sys ", "IDENTIFIER_INVALID")]
    [InlineData("ｓｙｓ", "objects", "IDENTIFIER_INVALID")]
    [InlineData("INFORMATION_SCHEMA", "TABLES", "OBJECT_NOT_ALLOWED")]
    [InlineData("dbo", "sysobjects", "OBJECT_NOT_ALLOWED")]
    [InlineData("dbo", "spt_values", "OBJECT_NOT_ALLOWED")]
    public void RelationalManifestParserTests_ReadTableRefusesSystemObjects(string schema, string name, string code)
    {
        var read = JsonSerializer.Serialize(new { manifestVersion = 1, engine = "Relational", provider = "SqlServer", version = "1.0.0", display = new { name = "x", description = "y" }, auth = new { type = "databaseLogin" }, operations = new object[]
        {
            new { key = "r", displayName = "R", description = "d", kind = "readTable", @object = new { schema, name }, columns = new[] { new { name = "c", type = "int" } }, keyColumns = new[] { "c" } },
        } });
        var describe = JsonSerializer.Serialize(new { manifestVersion = 1, engine = "Relational", provider = "SqlServer", version = "1.0.0", display = new { name = "x", description = "y" }, auth = new { type = "databaseLogin" }, operations = new object[]
        {
            new { key = "d", displayName = "D", description = "d", kind = "describeSchema", objects = new[] { new { schema, name } } },
        } });

        Assert.Contains(RelationalManifestParser.Parse(read, SqlServer).Errors, e => e.Code == code);
        Assert.Contains(RelationalManifestParser.Parse(describe, SqlServer).Errors, e => e.Code == code);
    }

    /// <summary>W36: the introspection proposal never proposes a system, padded or non-ASCII object.</summary>
    [Fact]
    public void IntrospectionProposalSkipsSystemObjects()
    {
        var columns = new[] { new IntrospectedColumn("c", "int", false, true) };
        var result = new IntrospectionResult(
            new[] { new IntrospectedObject("sys", "objects", false, columns), new IntrospectedObject("dbo", "sysjunk", false, columns), new IntrospectedObject("sys ", "x", false, columns), new IntrospectedObject("dbo", "Orders", false, columns) }, false, null, null);

        var proposal = IntrospectionProposalBuilder.Build(result, 1_000_000);

        Assert.Equal(1, proposal.ObjectCount);
        Assert.Contains("\"Orders\"", proposal.ManifestJson, StringComparison.Ordinal);
        Assert.DoesNotContain("sysjunk", proposal.ManifestJson, StringComparison.Ordinal);
    }

    /// <summary>W37: error 8649 maps to DB_QUERY_TOO_EXPENSIVE.</summary>
    [Fact]
    public void SqlServerErrorMapperTests_Maps8649() => Assert.Equal(RelationalErrorCodes.DbQueryTooExpensive, SqlServerErrorMapper.MapNumber(8649));

    /// <summary>W37: the cost limit a connection runs under: Default is the operator value (1 to 10,000, default 100), Custom its own, Off is 0.</summary>
    [Fact]
    public void CostLimitResolution()
    {
        Assert.Equal(100, new RelationalEngineOptions().EffectiveQueryCostLimit());
        Assert.Equal(7, new RelationalEngineOptions { QueryCostLimit = 7 }.EffectiveQueryCostLimit());
        Assert.Equal(10_000, new RelationalEngineOptions { QueryCostLimit = 99_999 }.EffectiveQueryCostLimit());
        Assert.Equal(100, RelationalLimits.ResolveQueryCostLimit(CostGuardMode.Default, null, 100));
        Assert.Equal(2500, RelationalLimits.ResolveQueryCostLimit(CostGuardMode.Custom, 2500, 100));
        Assert.Equal(0, RelationalLimits.ResolveQueryCostLimit(CostGuardMode.Off, null, 100));
        var policy = new DatabaseTargetPolicy(new RelationalEngineOptions { AllowedServers = new List<string> { "db1" } }, "Production");
        Assert.Equal(RelationalErrorCodes.ServerNotAllowed, policy.CheckDetails(new ConnectionDetails("db1", 1433, "d", EncryptMode.Mandatory, false, true, CostGuardMode.Custom, null)));
        Assert.Equal(RelationalErrorCodes.ServerNotAllowed, policy.CheckDetails(new ConnectionDetails("db1", 1433, "d", EncryptMode.Mandatory, false, true, CostGuardMode.Default, 5)));
        Assert.Null(policy.CheckDetails(new ConnectionDetails("db1", 1433, "d", EncryptMode.Mandatory, false, true, CostGuardMode.Custom, 5)));
    }

    /// <summary>W33: the connection string never holds the password; the password is only in the credential's secure string.</summary>
    [Fact]
    public void SqlServerConnectionBuilderTests_PasswordNeverInConnectionString()
    {
        const string marker = "Mrk-7f3a91-NotAPassword";
        using var login = DatabaseLogin.SqlPassword("some_login", marker, "v1");
        var details = new ConnectionDetails("db1.example.org", 1433, "d", EncryptMode.Mandatory, false, true);

        var settings = SqlServerConnectionBuilder.Build(details, IPAddress.Parse("203.0.113.9"), login);

        Assert.DoesNotContain(marker, settings.ConnectionString, StringComparison.Ordinal);
        Assert.DoesNotContain("some_login", settings.ConnectionString, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", settings.ConnectionString, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(settings.Credential);
        settings.Secret?.Dispose();
    }

    /// <summary>W32: a SQL login bound to another server is refused LOGIN_HOST_MISMATCH before any connection is attempted; a login with no bound server is refused outside Development.</summary>
    [Fact]
    public async Task RelationalHostBindingTests_BoundServerMismatch_Refused()
    {
        var provider = new SqlServerRelationalProvider(NullLogger<SqlServerRelationalProvider>.Instance, new SystemHostAddressResolver(), StaticPlatformFingerprintSource.None);
        var details = new ConnectionDetails("db1.example.org", 1433, "d", EncryptMode.Mandatory, false, true);
        var production = new DatabaseTargetPolicy(new RelationalEngineOptions { AllowedServers = new List<string> { "db1.example.org" } }, "Production");
        var probe = new ApprovedQueryOperation("SELECT 1 AS One", Array.Empty<RelationalParameter>(), new[] { new RelationalColumnDeclaration("One", "int", false) });
        var limits = new RelationalExecutionLimits(10, RelationalLimits.DefaultMaxBytes, 5);

        using var other = DatabaseLogin.SqlPassword("u", "p", "v1", DatabaseServerKey.For("elsewhere.example.org", 1433));
        using var unbound = DatabaseLogin.SqlPassword("u", "p", "v1");

        var mismatch = await provider.ExecuteReadAsync(new RelationalReadRequest(new RelationalCallContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), details, other, limits, production), probe), default);
        var notBound = await provider.ExecuteReadAsync(new RelationalReadRequest(new RelationalCallContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), details, unbound, limits, production), probe), default);

        Assert.Equal(RelationalErrorCodes.LoginHostMismatch, mismatch.ErrorCode);
        Assert.Equal(RelationalErrorCodes.LoginHostMismatch, notBound.ErrorCode);
    }

    /// <summary>W32: the comparison key ignores case, the instance suffix and one trailing dot and includes the port.</summary>
    [Fact]
    public void DatabaseServerKey_Canonical()
    {
        Assert.Equal("db1.example.org:1433", DatabaseServerKey.For("DB1.Example.ORG.", 1433));
        Assert.Equal("localhost:1433", DatabaseServerKey.For(@"localhost\SRI", 1433));
        Assert.NotEqual(DatabaseServerKey.For("db1", 1433), DatabaseServerKey.For("db1", 1434));
    }

    /// <summary>W29: the release callback of a login runs once on Dispose (the Broker source revokes its lease there) and the buffer is zeroed first.</summary>
    [Fact]
    public void DatabaseLogin_ReleaseRunsOnceOnDispose()
    {
        var calls = 0;
        var login = DatabaseLogin.SqlPassword("u", "p", "v1", "db1:1433", () => calls++);

        login.Dispose();
        login.Dispose();

        Assert.Equal(1, calls);
        Assert.Throws<ObjectDisposedException>(() => login.UsePassword(p => p.Length));
    }
}
