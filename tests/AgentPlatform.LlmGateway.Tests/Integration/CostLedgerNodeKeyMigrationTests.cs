// File: CostLedgerNodeKeyMigrationTests.cs
// Proves migration 0035_Observability_CostLedgerNodeKey.sql on a real SQL Server. It builds a
// throwaway database, applies every schema script BEFORE 0035, writes a CostLedger row the way the
// old code did, then applies 0035 (and anything after it) with the same DbUp setup the migration tool
// uses. The old row must be unchanged with a NULL NodeKey (no backfill), the column must be nullable,
// the (RunId, NodeKey) index must exist, and the script must be journaled. The scratch database is
// dropped at the end; the shared test database is never altered.
//
// The scratch database switches foreign-key checking off on CostLedger only so a ledger row can be
// written without seeding a whole tenant and run; the migration does not touch those constraints.

using AgentPlatform.Tests.Shared;
using System.Reflection;
using DbUp;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.LlmGateway.Tests.Integration;

/// <summary>Real-database test of the 0035 CostLedger node key migration.</summary>
public sealed class CostLedgerNodeKeyMigrationTests
{
    private const string ScriptMarker = ".Scripts.Schema.";
    private const string NodeKeyScriptPrefix = "0035_";

    /// <summary>Applying 0035 to a database that already has ledger rows leaves them untouched and adds a nullable, indexed NodeKey.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Create a scratch database and apply every schema script before 0035.
    /// 2. Insert a ledger row as the old code wrote it (no NodeKey column exists yet).
    /// 3. Apply the remaining schema scripts (0035 onward).
    /// 4. Assert the row is unchanged and NodeKey is NULL, the column is nullable, the index covers two columns and the script is journaled.
    /// 5. Drop the scratch database.
    /// </remarks>
    [ScratchDatabaseFact]
    public void Migration0035_AppliedOverExistingRows_IsAdditiveAndLeavesRowsUnchanged()
    {
        var scratchName = "AgentPlatformMig" + Guid.NewGuid().ToString("N")[..12];
        var scratch = $@"Server=.\SRI;Database={scratchName};Trusted_Connection=True;TrustServerCertificate=True;";
        var master = @"Server=.\SRI;Database=master;Trusted_Connection=True;TrustServerCertificate=True;";
        var assembly = Assembly.Load("AgentPlatform.DataModel.Migrations");
        try
        {
            EnsureDatabase.For.SqlDatabase(scratch);

            Apply(scratch, assembly, name => IsSchemaScript(name) && !IsAtOrAfter0035(name));

            var runId = Guid.NewGuid();
            var tenantId = Guid.NewGuid();
            var recordedAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            Exec(scratch, @"
                ALTER TABLE observability.CostLedger NOCHECK CONSTRAINT ALL;
                INSERT INTO observability.CostLedger (CostLedgerId, RunId, TenantId, Provider, Model, PromptTokens, CompletionTokens, CostUsd, RecordedAt)
                VALUES (NEWID(), @R, @T, 'anthropic', 'claude-x', 11, 22, 0.1234, @At);",
                ("@R", runId), ("@T", tenantId), ("@At", recordedAt));
            Assert.Equal(0, Scalar<int>(scratch, "SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('observability.CostLedger') AND name = 'NodeKey'"));

            Apply(scratch, assembly, IsSchemaScript);

            Assert.Equal(1, Scalar<int>(scratch, "SELECT COUNT(*) FROM observability.CostLedger"));
            Assert.Equal(1, Scalar<int>(scratch,
                @"SELECT COUNT(*) FROM observability.CostLedger WHERE RunId = @R AND TenantId = @T AND Provider = 'anthropic' AND Model = 'claude-x'
                  AND PromptTokens = 11 AND CompletionTokens = 22 AND CostUsd = 0.1234 AND RecordedAt = @At AND NodeKey IS NULL",
                ("@R", runId), ("@T", tenantId), ("@At", recordedAt)));
            Assert.Equal(1, Scalar<int>(scratch, "SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('observability.CostLedger') AND name = 'NodeKey' AND is_nullable = 1"));
            Assert.Equal(2, Scalar<int>(scratch,
                @"SELECT COUNT(*) FROM sys.index_columns ic JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
                  WHERE i.object_id = OBJECT_ID('observability.CostLedger') AND i.name = 'IX_CostLedger_Run_NodeKey'"));
            Assert.Equal(1, Scalar<int>(scratch, "SELECT COUNT(*) FROM dbo.SchemaMigrationsJournal WHERE ScriptName LIKE '%0035_Observability_CostLedgerNodeKey.sql'"));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            Exec(master, $"IF DB_ID('{scratchName}') IS NOT NULL BEGIN ALTER DATABASE [{scratchName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{scratchName}]; END");
        }
    }

    /// <summary>True for an embedded schema migration script.</summary>
    /// <param name="resourceName">The embedded resource name.</param>
    private static bool IsSchemaScript(string resourceName) => resourceName.Contains(ScriptMarker, StringComparison.Ordinal);

    /// <summary>True for script 0035 and every later one, by the numeric prefix of the file name.</summary>
    /// <param name="resourceName">The embedded resource name.</param>
    private static bool IsAtOrAfter0035(string resourceName)
    {
        var file = resourceName[(resourceName.IndexOf(ScriptMarker, StringComparison.Ordinal) + ScriptMarker.Length)..];
        return string.CompareOrdinal(file, NodeKeyScriptPrefix) >= 0;
    }

    /// <summary>Applies the selected embedded scripts with the migration tool's own DbUp settings.</summary>
    /// <param name="connectionString">The scratch database.</param>
    /// <param name="assembly">The migrations assembly holding the embedded scripts.</param>
    /// <param name="filter">Selects the scripts to apply.</param>
    private static void Apply(string connectionString, Assembly assembly, Func<string, bool> filter)
    {
        var result = DeployChanges.To.SqlDatabase(connectionString)
            .WithScriptsEmbeddedInAssembly(assembly, filter)
            .JournalToSqlTable("dbo", "SchemaMigrationsJournal")
            .WithTransactionPerScript()
            .LogToNowhere()
            .Build()
            .PerformUpgrade();
        Assert.True(result.Successful, result.Error?.ToString());
    }

    /// <summary>Runs a statement with parameters.</summary>
    /// <param name="connectionString">The database to run against.</param>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Named parameter values.</param>
    private static void Exec(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    /// <summary>Runs a scalar query with parameters.</summary>
    /// <param name="connectionString">The database to run against.</param>
    /// <param name="sql">The query.</param>
    /// <param name="parameters">Named parameter values.</param>
    private static T Scalar<T>(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)command.ExecuteScalar()!;
    }
}
