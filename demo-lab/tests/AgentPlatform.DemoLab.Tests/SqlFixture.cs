// File: SqlFixture.cs. xUnit fixture that creates a small throwaway database DemoLabErpTest_<random> on SQL Server
// (default server .\SRI, Windows authentication; env DEMOLAB_TEST_SQL overrides the server), seeds the lab data, and
// drops it afterwards. When SQL Server is unreachable the fixture records the reason and tests skip. It never touches
// any other database.
using AgentPlatform.DemoLab.ErpDb;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.DemoLab.Tests;

/// <summary>Collection that serialises every SQL-backed test class and shares one seeded database.</summary>
[CollectionDefinition("sql")]
public sealed class SqlCollection : ICollectionFixture<SqlFixture> { }

/// <summary>Creates, seeds and drops the test database.</summary>
public sealed class SqlFixture : IAsyncLifetime
{
    private string? _dbName;

    /// <summary>The server part of the connection string.</summary>
    public static string Server => Environment.GetEnvironmentVariable("DEMOLAB_TEST_SQL") ?? @".\SRI";

    /// <summary>True when the database was created and seeded.</summary>
    public bool Available { get; private set; }

    /// <summary>Why SQL-backed tests are skipped, when they are.</summary>
    public string SkipReason { get; private set; } = "";

    /// <summary>Connection string to the seeded test database.</summary>
    public string ConnectionString { get; private set; } = "";

    /// <summary>Builds a connection string for a database on the test server (Windows auth, short timeout).</summary>
    public static string ConnectionFor(string database) =>
        $"Server={Server};Database={database};Integrated Security=true;TrustServerCertificate=true;Connect Timeout=8";

    /// <summary>
    /// Creates a new empty database with a unique DemoLabErpTest_ name and returns its name.
    /// Steps: connect to master, CREATE DATABASE with the random name (letters and digits only).
    /// </summary>
    public static async Task<string> CreateDatabaseAsync()
    {
        var name = "DemoLabErpTest_" + Guid.NewGuid().ToString("N")[..12];
        await using var conn = new SqlConnection(ConnectionFor("master"));
        await conn.OpenAsync();
        await using var cmd = new SqlCommand($"CREATE DATABASE [{name}]", conn);
        await cmd.ExecuteNonQueryAsync();
        return name;
    }

    /// <summary>Drops a test database created by this class (refuses any name without the test prefix).</summary>
    public static async Task DropDatabaseAsync(string name)
    {
        if (!name.StartsWith("DemoLabErpTest_", StringComparison.Ordinal)) throw new InvalidOperationException("Refusing to drop a non-test database.");
        SqlConnection.ClearAllPools();
        await using var conn = new SqlConnection(ConnectionFor("master"));
        await conn.OpenAsync();
        await using var cmd = new SqlCommand($"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}];", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Creates and seeds the shared database; on a SQL failure records the skip reason (no retry loop).</summary>
    public async Task InitializeAsync()
    {
        try
        {
            await using var probe = new SqlConnection(ConnectionFor("master"));
            await probe.OpenAsync();
        }
        catch (SqlException ex)
        {
            SkipReason = "SQL Server not reachable for demo lab tests (" + Server + "): " + ex.Message;
            return;
        }
        // Reachable: any later failure is a real error and must surface, not skip.
        _dbName = await CreateDatabaseAsync();
        ConnectionString = ConnectionFor(_dbName);
        await ErpSeeder.SeedAsync(ConnectionString, reset: false);
        Available = true;
    }

    /// <summary>Drops the shared database.</summary>
    public async Task DisposeAsync()
    {
        if (_dbName is not null) await DropDatabaseAsync(_dbName);
    }
}
