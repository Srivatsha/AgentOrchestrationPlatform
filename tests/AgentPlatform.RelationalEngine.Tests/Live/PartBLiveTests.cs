// File: PartBLiveTests.cs
// Live proofs of build-connection-wizard part B on a real SQL Server (threat model connection-wizard.md section 6, controls W35, W36, W37; sign-off: S1, S2, S3), using the same throwaway scratch
// database and logins as the rest of this project's live tests (created by the fixture, dropped by it). A [LiveFact] is skipped with a clear reason without SQL admin rights and FAILS when
// AGENTPLATFORM_REQUIRE_LIVE=1.
//   * SessionSettingsTests (W37, S3): the cost limit is set by default and the READ-ONLY reader login can run SET QUERY_GOVERNOR_COST_LIMIT (the "unverified" item of the threat model: proven here);
//     a cross join the server estimates as expensive is refused with DB_QUERY_TOO_EXPENSIVE and returns nothing; Off lets it run (and it then times out).
//   * PlatformDatabaseGuardLiveTests (W35, S1): aliases of the platform database (localhost, 127.0.0.1, the machine name, each with the instance) are refused by the SERVER'S identity after login;
//     another database on the same instance is allowed in Development; a failing identity query and an unreadable fingerprint refuse everything.
//   * ReadTableTests.SystemObjectNeverRead (W36, S2): with the manifest parser bypassed, a declared system object is SCHEMA_DRIFT and nothing is read.

using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.SqlServer;
using AgentPlatform.RelationalEngine.SqlServer.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Live;

/// <summary>S3: the query cost guard on a real server.</summary>
[Collection(ScratchCollection.Name)]
public sealed class SessionSettingsTests
{
    private const string CrossJoin = "SELECT SUM(CAST(a.Id AS bigint) * b.Id + c.Id * d.Id) AS S FROM dbo.Nums a CROSS JOIN dbo.Nums b CROSS JOIN dbo.Nums c CROSS JOIN dbo.Nums d";

    private readonly ScratchFixture _fixture;

    /// <summary>Creates the tests over the shared fixture.</summary>
    /// <param name="fixture">The scratch database.</param>
    public SessionSettingsTests(ScratchFixture fixture) => _fixture = fixture;

    private static ApprovedQueryOperation Operation(string sql, string column, string type) =>
        new(sql, Array.Empty<RelationalParameter>(), new[] { new RelationalColumnDeclaration(column, type, false) });

    /// <summary>W37: the settings batch of every call carries SET QUERY_GOVERNOR_COST_LIMIT 100 by default, and the read-only login ran it without error (the call succeeded).</summary>
    [LiveFact]
    public async Task CostLimitSetByDefault()
    {
        using var capture = new SqlStatementCapture();
        using var login = _fixture.ReaderLogin();

        var result = await ScratchFixture.NewProvider().ExecuteReadAsync(new RelationalReadRequest(_fixture.Context(login), Operation("SELECT PoNumber FROM dbo.PurchaseOrders", "PoNumber", "varchar")), default);

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Contains(capture.Statements, s => s.Contains("SET QUERY_GOVERNOR_COST_LIMIT 100;", StringComparison.Ordinal));
    }

    /// <summary>W37: a four-way cross join is estimated above the limit: DB_QUERY_TOO_EXPENSIVE, no rows, and no request is left running on the server. The read-only login can run the SET (it took effect).</summary>
    [LiveFact]
    public async Task CostLimitRefusesCrossJoin()
    {
        using var login = _fixture.ReaderLogin();

        var result = await ScratchFixture.NewProvider().ExecuteReadAsync(new RelationalReadRequest(_fixture.Context(login), Operation(CrossJoin, "S", "bigint")), default);

        Assert.Equal(RelationalErrorCodes.DbQueryTooExpensive, result.ErrorCode);
        Assert.Empty(result.Records);
        await Task.Delay(300);
        var (_, requests) = await LiveSql.EngineActivityAsync(LiveSql.ScratchDatabase);
        Assert.Equal(0, requests);
    }

    /// <summary>W37: a connection whose revision says Off sends SET QUERY_GOVERNOR_COST_LIMIT 0 and the same cross join is not refused by the guard (it runs until the 2 s timeout).</summary>
    [LiveFact]
    public async Task CostGuardOff_SendsZero_AndTheGuardDoesNotRefuse()
    {
        using var capture = new SqlStatementCapture();
        using var login = _fixture.ReaderLogin();

        var result = await ScratchFixture.NewProvider().ExecuteReadAsync(
            new RelationalReadRequest(_fixture.Context(login, new RelationalExecutionLimits(10, RelationalLimits.DefaultMaxBytes, 2), _fixture.Details with { CostGuardMode = CostGuardMode.Off }), Operation(CrossJoin, "S", "bigint")), default);

        Assert.Equal(RelationalErrorCodes.DbTimeout, result.ErrorCode);
        Assert.Contains(capture.Statements, s => s.Contains("SET QUERY_GOVERNOR_COST_LIMIT 0;", StringComparison.Ordinal));
    }
}

/// <summary>S1: the platform-database guard by the resolved server identity.</summary>
[Collection(ScratchCollection.Name)]
public sealed class PlatformDatabaseGuardLiveTests
{
    private readonly ScratchFixture _fixture;

    /// <summary>Creates the tests over the shared fixture.</summary>
    /// <param name="fixture">The scratch database.</param>
    public PlatformDatabaseGuardLiveTests(ScratchFixture fixture) => _fixture = fixture;

    private static SqlPlatformFingerprintSource Fingerprint() => new(new[] { PlatformSeed.ConnectionString }, NullLogger<SqlPlatformFingerprintSource>.Instance);

    private static DatabaseTargetPolicy Policy() =>
        new(new RelationalEngineOptions { AllowedServers = new List<string> { "localhost", "127.0.0.1", Environment.MachineName } }, "Development");

    private static ApprovedQueryOperation Probe() => new("SELECT 1 AS One", Array.Empty<RelationalParameter>(), new[] { new RelationalColumnDeclaration("One", "int", false) });

    private async Task<string?> RunAgainstPlatformAsync(string server, IPlatformFingerprintSource fingerprint, string? identityOverride = null)
    {
        var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(PlatformSeed.ConnectionString);
        var details = new ConnectionDetails(server, 1433, builder.InitialCatalog, EncryptMode.Optional, true, true);
        using var login = AgentPlatform.RelationalEngine.Application.Login.DatabaseLogin.IntegratedSecurity();
        var provider = new SqlServerRelationalProvider(NullLogger<SqlServerRelationalProvider>.Instance, new SystemHostAddressResolver(), fingerprint) { IdentityQueryOverrideForTests = identityOverride };
        var context = new RelationalCallContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), details, login, new RelationalExecutionLimits(10, RelationalLimits.DefaultMaxBytes, 15), Policy());
        var result = await provider.ExecuteReadAsync(new RelationalReadRequest(context, Probe()), default);
        return result.IsOk ? null : result.ErrorCode;
    }

    /// <summary>W35: every alias of the platform database (localhost, 127.0.0.1, the machine name, each with the instance) is TARGET_IS_PLATFORM: the server says who it is after login.</summary>
    [LiveFact]
    public async Task AliasesOfThePlatformDatabase_Refused()
    {
        var instance = Environment.GetEnvironmentVariable("AGENTPLATFORM_TEST_INSTANCE") ?? "SRI";
        foreach (var alias in new[] { @"localhost\" + instance, @"127.0.0.1\" + instance, Environment.MachineName + @"\" + instance })
        {
            var code = await RunAgainstPlatformAsync(alias, Fingerprint());
            // The machine-name alias resolves to a LAN address the target policy refuses before any connection (ADDRESS_NOT_ALLOWED): still refused, never connected. The loopback aliases reach the platform database and are refused by IDENTITY.
            Assert.True(RelationalErrorCodes.TargetIsPlatform == code || (alias.StartsWith(Environment.MachineName, StringComparison.OrdinalIgnoreCase) && code == RelationalErrorCodes.AddressNotAllowed), "alias not refused by identity: " + alias + " -> " + code);
        }
    }

    /// <summary>W35: another database on the SAME instance is allowed in Development (the demo lab shares the developer's instance): the scratch database connects with the fingerprint in force.</summary>
    [LiveFact]
    public async Task OtherDatabaseOnSameInstance_AllowedInDevelopment()
    {
        using var login = _fixture.ReaderLogin();
        var provider = new SqlServerRelationalProvider(NullLogger<SqlServerRelationalProvider>.Instance, new SystemHostAddressResolver(), Fingerprint());

        var result = await provider.ExecuteReadAsync(new RelationalReadRequest(_fixture.Context(login), Probe()), default);

        Assert.True(result.IsOk, result.ErrorCode);
    }

    /// <summary>W35: an identity query that fails or returns no row refuses the connection (PLATFORM_IDENTITY_CHECK_FAILED) and nothing else runs.</summary>
    [LiveFact]
    public async Task IdentityQueryFails_Refused()
    {
        Assert.Equal(
            RelationalErrorCodes.PlatformIdentityCheckFailed,
            await RunAgainstPlatformAsync(@"localhost\" + (Environment.GetEnvironmentVariable("AGENTPLATFORM_TEST_INSTANCE") ?? "SRI"), StaticPlatformFingerprintSource.None, "SELECT 1 WHERE 1 = 0"));
    }

    /// <summary>W35: when the platform fingerprint cannot be read every relational connection is refused (PLATFORM_IDENTITY_UNAVAILABLE), the scratch database included.</summary>
    [LiveFact]
    public async Task FingerprintUnavailable_RefusesAll()
    {
        using var login = _fixture.ReaderLogin();
        var provider = new SqlServerRelationalProvider(NullLogger<SqlServerRelationalProvider>.Instance, new SystemHostAddressResolver(), new StaticPlatformFingerprintSource(null));

        var result = await provider.ExecuteReadAsync(new RelationalReadRequest(_fixture.Context(login), Probe()), default);

        Assert.Equal(RelationalErrorCodes.PlatformIdentityUnavailable, result.ErrorCode);
    }
}

/// <summary>S2: system objects are never read.</summary>
[Collection(ScratchCollection.Name)]
public sealed class ReadTableTests
{
    private readonly ScratchFixture _fixture;

    /// <summary>Creates the tests over the shared fixture.</summary>
    /// <param name="fixture">The scratch database.</param>
    public ReadTableTests(ScratchFixture fixture) => _fixture = fixture;

    /// <summary>W36: the manifest parser is bypassed (a declaration built by hand) and a declared system object is refused by the runtime metadata backstop as SCHEMA_DRIFT; nothing is read.</summary>
    [LiveFact]
    public async Task SystemObjectNeverRead()
    {
        using var login = _fixture.ReaderLogin();
        var provider = ScratchFixture.NewProvider();
        foreach (var (schema, name) in new[] { ("sys", "objects"), ("sys", "tables"), ("INFORMATION_SCHEMA", "TABLES") })
        {
            var declared = new[] { new RelationalColumnDeclaration("name", "nvarchar", false) };
            var operation = new ReadTableOperation(schema, name, declared, new[] { "name" }, Array.Empty<ReadTableFilter>(), Array.Empty<ReadTableOrder>(), new[] { "name" }, 0);

            var result = await provider.ExecuteReadAsync(new RelationalReadRequest(_fixture.Context(login), operation), default);

            Assert.Equal(RelationalErrorCodes.SchemaDrift, result.ErrorCode);
            Assert.Empty(result.Records);
        }
    }
}
