// File: LiveSql.cs
// Helpers of the LIVE tests that run against the REAL local SQL Server (.\SRI): the admin connection (Windows authentication, sysadmin), typed command helpers,
// an in-memory password generator, and the [LiveFact]/[LiveTheory] attributes that SKIP a test with a clear reason when SQL admin rights are not available
// (never silently green). Live tests only ever touch (a) the platform TEST database named by AGENTPLATFORM_TEST_DATABASE (TestDatabase refuses AgentPlatformDev),
// (b) the scratch database AgentPlatformRelData_Scratch and (c) DemoLabErpTest_Rel, all created and dropped by their own fixtures. Passwords are generated at
// test time in memory; none is committed or placed in configuration. Setting AGENTPLATFORM_REQUIRE_LIVE=1 turns every skip into a FAILURE (the attributes then do not
// skip, so the test runs and fails on the missing server or rights, and LiveEnvironmentGate fails first with the reason), for CI or an owner who must not accept a green skip.

using System.Data;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Live;

/// <summary>Admin access to the local SQL Server for live tests.</summary>
internal static class LiveSql
{
    /// <summary>The scratch database name (letters, digits and underscores; created and dropped by the fixture).</summary>
    public const string ScratchDatabase = "AgentPlatformRelData_Scratch";

    /// <summary>Gets whether AGENTPLATFORM_REQUIRE_LIVE=1 is set: skips become failures.</summary>
    public static bool RequireLive { get; } = Environment.GetEnvironmentVariable("AGENTPLATFORM_REQUIRE_LIVE") == "1";

    /// <summary>Gets the reason live tests cannot run, or null when SQL Server is reachable and the Windows identity is a sysadmin.</summary>
    public static string? UnavailableReason { get; } = Probe();

    /// <summary>Builds an admin connection string for a database.</summary>
    /// <param name="database">The database name (a constant of this project, never user input).</param>
    /// <returns>The connection string.</returns>
    public static string AdminConnectionString(string database = "master") =>
        $@"Server=.\SRI;Database={database};Trusted_Connection=True;TrustServerCertificate=True;Encrypt=Optional;Connect Timeout=10;Application Name=AgentPlatform.Relational.TestAdmin";

    /// <summary>Generates a random password of letters and digits (safe inside a CREATE LOGIN statement, satisfies the usual complexity rules).</summary>
    /// <returns>A new 28-character password.</returns>
    public static string NewPassword()
    {
        const string alphabet = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var chars = new char[28];
        chars[0] = 'Q';
        chars[1] = 'z';
        chars[2] = '7';
        for (var i = 3; i < chars.Length; i++)
        {
            chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        }

        return new string(chars);
    }

    /// <summary>Runs a batch as the admin identity.</summary>
    /// <param name="database">The database to run in.</param>
    /// <param name="sql">The batch (constants of the tests; values go through <paramref name="parameters"/>).</param>
    /// <param name="parameters">Typed parameters.</param>
    /// <returns>A task.</returns>
    public static async Task ExecAsync(string database, string sql, params SqlParameter[] parameters)
    {
        await using var connection = new SqlConnection(AdminConnectionString(database));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        command.Parameters.AddRange(parameters);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Runs a query as the admin identity and returns the first column of the first row as a long (0 when no row or NULL).</summary>
    /// <param name="database">The database to run in.</param>
    /// <param name="sql">The query.</param>
    /// <param name="parameters">Typed parameters.</param>
    /// <returns>The value.</returns>
    public static async Task<long> ScalarAsync(string database, string sql, params SqlParameter[] parameters)
    {
        await using var connection = new SqlConnection(AdminConnectionString(database));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddRange(parameters);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? 0 : Convert.ToInt64(value);
    }

    /// <summary>Creates a typed Guid parameter.</summary>
    /// <param name="name">The parameter name with @.</param>
    /// <param name="value">The value.</param>
    /// <returns>The parameter.</returns>
    public static SqlParameter Guid(string name, System.Guid value) => new() { ParameterName = name, SqlDbType = SqlDbType.UniqueIdentifier, Value = value };

    /// <summary>Creates a typed NVarChar parameter.</summary>
    /// <param name="name">The parameter name with @.</param>
    /// <param name="value">The value.</param>
    /// <returns>The parameter.</returns>
    public static SqlParameter Text(string name, string value) => new() { ParameterName = name, SqlDbType = SqlDbType.NVarChar, Size = 4000, Value = value };

    /// <summary>Counts the engine's sessions and requests in a database (filtered on DB_ID of that database, never on others).</summary>
    /// <param name="database">The database name (a constant of this project).</param>
    /// <returns>Open engine sessions and running engine requests.</returns>
    public static async Task<(long Sessions, long Requests)> EngineActivityAsync(string database)
    {
        var sessions = await ScalarAsync(
            "master",
            "SELECT COUNT(*) FROM sys.dm_exec_sessions s WHERE s.database_id = DB_ID(@D) AND s.program_name = N'AgentPlatform.Relational' AND s.is_user_process = 1;",
            Text("@D", database));
        var requests = await ScalarAsync(
            "master",
            "SELECT COUNT(*) FROM sys.dm_exec_requests r JOIN sys.dm_exec_sessions s ON s.session_id = r.session_id WHERE r.database_id = DB_ID(@D) AND s.program_name = N'AgentPlatform.Relational' AND s.is_user_process = 1;",
            Text("@D", database));
        return (sessions, requests);
    }

    /// <summary>Tests whether SQL Server answers and the identity is a sysadmin.</summary>
    private static string? Probe()
    {
        try
        {
            using var connection = new SqlConnection(AdminConnectionString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT IS_SRVROLEMEMBER('sysadmin');";
            return Convert.ToInt32(command.ExecuteScalar()) == 1 ? null : "the Windows identity is not a sysadmin on .\\SRI, so live relational tests cannot create their scratch database and logins";
        }
        catch (SqlException)
        {
            return "SQL Server .\\SRI is not reachable with Windows authentication, so live relational tests cannot run";
        }
    }
}

/// <summary>A fact that is skipped, with a clear reason, when the local SQL Server or its admin rights are unavailable.</summary>
public sealed class LiveFactAttribute : FactAttribute
{
    /// <summary>Sets the skip reason when live SQL access is unavailable.</summary>
    public LiveFactAttribute()
    {
        if (!LiveSql.RequireLive && LiveSql.UnavailableReason is { } reason)
        {
            Skip = "LIVE SKIPPED: " + reason;
        }
    }
}

/// <summary>A theory that is skipped, with a clear reason, when the local SQL Server or its admin rights are unavailable.</summary>
public sealed class LiveTheoryAttribute : TheoryAttribute
{
    /// <summary>Sets the skip reason when live SQL access is unavailable.</summary>
    public LiveTheoryAttribute()
    {
        if (!LiveSql.RequireLive && LiveSql.UnavailableReason is { } reason)
        {
            Skip = "LIVE SKIPPED: " + reason;
        }
    }
}

/// <summary>With AGENTPLATFORM_REQUIRE_LIVE=1 this test fails, with the reason, when live SQL access or the lab seeder is unavailable; without the switch it passes.</summary>
public sealed class LiveEnvironmentGate
{
    /// <summary>Fails when live tests are required but cannot run.</summary>
    [Fact]
    public void LiveTestsCanRunWhenRequired()
    {
        if (!LiveSql.RequireLive)
        {
            return;
        }

        Assert.True(LiveSql.UnavailableReason is null, "AGENTPLATFORM_REQUIRE_LIVE=1 but " + LiveSql.UnavailableReason);
        Assert.True(File.Exists(DemoLabProofTests.SeederProject()), "AGENTPLATFORM_REQUIRE_LIVE=1 but the lab seeder project demo-lab/erp-db was not found");
    }
}
