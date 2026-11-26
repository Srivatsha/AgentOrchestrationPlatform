// File: CompositeForeignKeyMigrationTests.cs
// Proves migration 0043_Llm_CompositeTenantProjectForeignKeys.sql (security control F1, with F2 for the cost ledger):
//   - on the shared, migrated test database a provider-key row naming one tenant and ANOTHER tenant's project is rejected
//     by the database (SQL error 547), while a consistent row is accepted;
//   - running the script again changes nothing;
//   - on a throwaway database built with every script before 0043, a mismatching row makes the script THROW with a count and
//     change nothing (the row survives, the old single-column key stays), and once the row is corrected the script applies.
// The scratch database is dropped at the end; the shared test database is only read from and written inside rows unique to a run.

using AgentPlatform.Tests.Shared;
using System.Reflection;

using DbUp;

using Microsoft.Data.SqlClient;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests.Integration;

public sealed class CompositeForeignKeyMigrationTests : IClassFixture<LlmKeysFixture>
{
    private const string ScriptMarker = ".Scripts.Schema.";
    private const string ScriptPrefix = "0043_";

    private readonly LlmKeysFixture _fx;

    /// <summary>Receives the shared database fixture.</summary>
    public CompositeForeignKeyMigrationTests(LlmKeysFixture fixture) => _fx = fixture;

    private const string InsertKeySql = @"
        INSERT INTO llm.ProjectProviderKeys (TenantId, ProjectId, ProviderId, Last4, StorageKind, VaultPath, UpdatedByUserId)
        VALUES (@T, @P, 'openai', 'ABCD', 'Vault', @Path, @U);";

    /// <summary>F1: a row naming tenant A and tenant B's project fails with 547; a consistent row is accepted.</summary>
    [Fact]
    public async Task F1_RowWithAnotherTenantsProject_IsRejectedBy_ForeignKey()
    {
        await using var connection = new SqlConnection(LlmKeysFixture.ConnectionString);
        await connection.OpenAsync();

        var ex = Assert.Throws<SqlException>(() => Insert(connection, _fx.TenantA, _fx.ProjectB1));
        Assert.Equal(547, ex.Number);

        var projectOfA = _fx.ProjectA2;
        Insert(connection, _fx.TenantA, projectOfA);
        Assert.Equal(1, Scalar<int>(connection, "SELECT COUNT(*) FROM llm.ProjectProviderKeys WHERE TenantId = @T AND ProjectId = @P", ("@T", _fx.TenantA), ("@P", projectOfA)));
        using var cleanup = connection.CreateCommand();
        cleanup.CommandText = "DELETE FROM llm.ProjectProviderKeys WHERE TenantId = @T AND ProjectId = @P";
        cleanup.Parameters.AddWithValue("@T", _fx.TenantA);
        cleanup.Parameters.AddWithValue("@P", projectOfA);
        cleanup.ExecuteNonQuery();
    }

    /// <summary>F1: both keys are composite on the migrated database, and running the whole script again is a no-op.</summary>
    [Fact]
    public void F1_RerunningTheScript_IsANoOp()
    {
        using var connection = new SqlConnection(LlmKeysFixture.ConnectionString);
        connection.Open();
        var before = ForeignKeySnapshot(connection);
        Assert.Equal(2, before.Count(f => f.Contains(":2", StringComparison.Ordinal)));

        foreach (var batch in ScriptBatches())
        {
            using var command = connection.CreateCommand();
            command.CommandText = batch;
            command.ExecuteNonQuery();
        }

        Assert.Equal(before, ForeignKeySnapshot(connection));
    }

    /// <summary>F1: with a mismatching row present the script throws with a count and changes nothing; once corrected it applies.</summary>
    [ScratchDatabaseFact]
    public void F1_GuardThrowsOnMismatchingRow_ThenAppliesAfterCorrection()
    {
        var scratchName = "AgentPlatformMig" + Guid.NewGuid().ToString("N")[..12];
        var scratch = $@"Server=.\SRI;Database={scratchName};Trusted_Connection=True;TrustServerCertificate=True;";
        var master = @"Server=.\SRI;Database=master;Trusted_Connection=True;TrustServerCertificate=True;";
        var assembly = Assembly.Load("AgentPlatform.DataModel.Migrations");
        try
        {
            EnsureDatabase.For.SqlDatabase(scratch);
            var before = Apply(scratch, assembly, name => IsSchemaScript(name) && !IsAtOrAfter(name));
            Assert.True(before.Successful, before.Error?.ToString());

            var tenantA = Guid.NewGuid();
            var tenantB = Guid.NewGuid();
            var project = Guid.NewGuid();
            using (var connection = new SqlConnection(scratch))
            {
                connection.Open();
                Exec(connection, "ALTER TABLE projects.Projects NOCHECK CONSTRAINT ALL; ALTER TABLE llm.ProjectProviderKeys NOCHECK CONSTRAINT ALL;");
                Exec(connection,
                    @"INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt) VALUES (@P, @B, 'mismatch', 'x', 1, @U, SYSUTCDATETIME());",
                    ("@P", project), ("@B", tenantB), ("@U", Guid.NewGuid()));
                Exec(connection, InsertKeySql, ("@T", tenantA), ("@P", project), ("@Path", "kv/x"), ("@U", Guid.NewGuid()));
            }

            var failed = Apply(scratch, assembly, IsSchemaScript);
            Assert.False(failed.Successful);
            Assert.Contains("1 llm.ProjectProviderKeys row(s)", failed.Error?.ToString());

            using (var connection = new SqlConnection(scratch))
            {
                connection.Open();
                Assert.Equal(1, Scalar<int>(connection, "SELECT COUNT(*) FROM llm.ProjectProviderKeys"));
                Assert.Equal(1, Scalar<int>(connection,
                    @"SELECT COUNT(*) FROM sys.foreign_key_columns c JOIN sys.foreign_keys f ON f.object_id = c.constraint_object_id WHERE f.name = 'FK_LlmProjectProviderKeys_Project'"));
                Exec(connection, "UPDATE llm.ProjectProviderKeys SET TenantId = @B", ("@B", tenantB));
            }

            var after = Apply(scratch, assembly, IsSchemaScript);
            Assert.True(after.Successful, after.Error?.ToString());
            using (var connection = new SqlConnection(scratch))
            {
                connection.Open();
                Assert.Equal(2, Scalar<int>(connection,
                    @"SELECT COUNT(*) FROM sys.foreign_key_columns c JOIN sys.foreign_keys f ON f.object_id = c.constraint_object_id WHERE f.name = 'FK_LlmProjectProviderKeys_Project'"));
                Assert.Equal(1, Scalar<int>(connection, "SELECT COUNT(*) FROM llm.ProjectProviderKeys"));
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            using var connection = new SqlConnection(master);
            connection.Open();
            Exec(connection, $"IF DB_ID('{scratchName}') IS NOT NULL BEGIN ALTER DATABASE [{scratchName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{scratchName}]; END");
        }
    }

    /// <summary>NB-5: a mismatching CostLedger row makes the script THROW with the count and leaves the old single-column ledger key; once corrected it applies.</summary>
    [ScratchDatabaseFact]
    public void F2_MismatchingCostLedgerRow_MakesScriptThrowWithCount_AndKeepsOldKey()
    {
        var scratchName = "AgentPlatformMig" + Guid.NewGuid().ToString("N")[..12];
        var scratch = $@"Server=.\SRI;Database={scratchName};Trusted_Connection=True;TrustServerCertificate=True;";
        var master = @"Server=.\SRI;Database=master;Trusted_Connection=True;TrustServerCertificate=True;";
        var assembly = Assembly.Load("AgentPlatform.DataModel.Migrations");
        const string ledgerKeyColumns = @"SELECT COUNT(*) FROM sys.foreign_key_columns c JOIN sys.foreign_keys f ON f.object_id = c.constraint_object_id WHERE f.name = 'FK_CostLedger_Project'";
        try
        {
            EnsureDatabase.For.SqlDatabase(scratch);
            var before = Apply(scratch, assembly, name => IsSchemaScript(name) && !IsAtOrAfter(name));
            Assert.True(before.Successful, before.Error?.ToString());

            var tenantA = Guid.NewGuid();
            var tenantB = Guid.NewGuid();
            var project = Guid.NewGuid();
            using (var connection = new SqlConnection(scratch))
            {
                connection.Open();
                Exec(connection, "ALTER TABLE projects.Projects NOCHECK CONSTRAINT ALL; ALTER TABLE observability.CostLedger NOCHECK CONSTRAINT ALL;");
                Exec(connection,
                    @"INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt) VALUES (@P, @B, 'mismatch', 'x', 1, @U, SYSUTCDATETIME());",
                    ("@P", project), ("@B", tenantB), ("@U", Guid.NewGuid()));
                Exec(connection,
                    @"INSERT INTO observability.CostLedger (TenantId, Provider, Model, PromptTokens, CompletionTokens, CostUsd, ProjectId) VALUES (@A, 'p', 'm', 1, 1, 0, @P);",
                    ("@A", tenantA), ("@P", project));
            }

            var failed = Apply(scratch, assembly, IsSchemaScript);
            Assert.False(failed.Successful);
            Assert.Contains("1 observability.CostLedger row(s)", failed.Error?.ToString());

            using (var connection = new SqlConnection(scratch))
            {
                connection.Open();
                Assert.Equal(1, Scalar<int>(connection, "SELECT COUNT(*) FROM observability.CostLedger"));
                Assert.Equal(1, Scalar<int>(connection, ledgerKeyColumns));
                Exec(connection, "UPDATE observability.CostLedger SET TenantId = @B", ("@B", tenantB));
            }

            var after = Apply(scratch, assembly, IsSchemaScript);
            Assert.True(after.Successful, after.Error?.ToString());
            using (var connection = new SqlConnection(scratch))
            {
                connection.Open();
                Assert.Equal(2, Scalar<int>(connection, ledgerKeyColumns));
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            using var connection = new SqlConnection(master);
            connection.Open();
            Exec(connection, $"IF DB_ID('{scratchName}') IS NOT NULL BEGIN ALTER DATABASE [{scratchName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{scratchName}]; END");
        }
    }

    /// <summary>Inserts a project key row for the given tenant and project, with a unique vault path.</summary>
    private static void Insert(SqlConnection connection, Guid tenant, Guid project) =>
        Exec(connection, InsertKeySql, ("@T", tenant), ("@P", project), ("@Path", $"kv/f1/{Guid.NewGuid():N}"), ("@U", LlmKeysFixture.DevUserId));

    /// <summary>
    /// Returns each project-scoped foreign key as "name:column count", so a test can see whether the key is single or composite.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Query the foreign key catalog for the two keys of interest.
    /// 2. Return name and column count per key, ordered by name.
    /// </remarks>
    private static List<string> ForeignKeySnapshot(SqlConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            @"SELECT f.name + ':' + CAST((SELECT COUNT(*) FROM sys.foreign_key_columns c WHERE c.constraint_object_id = f.object_id) AS varchar(5))
              FROM sys.foreign_keys f WHERE f.name IN ('FK_LlmProjectProviderKeys_Project', 'FK_CostLedger_Project') ORDER BY f.name";
        using var reader = command.ExecuteReader();
        var list = new List<string>();
        while (reader.Read())
        {
            list.Add(reader.GetString(0));
        }

        return list;
    }

    /// <summary>Reads the embedded script and splits it into GO-separated batches.</summary>
    private static IEnumerable<string> ScriptBatches()
    {
        var assembly = Assembly.Load("AgentPlatform.DataModel.Migrations");
        var name = assembly.GetManifestResourceNames().Single(n => IsSchemaScript(n) && n.Contains(ScriptMarker + ScriptPrefix, StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
        var text = reader.ReadToEnd();
        return System.Text.RegularExpressions.Regex.Split(text, @"^\s*GO\s*$", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Where(b => !string.IsNullOrWhiteSpace(b));
    }

    /// <summary>True when the embedded resource is a schema migration script.</summary>
    private static bool IsSchemaScript(string resourceName) => resourceName.Contains(ScriptMarker, StringComparison.Ordinal);

    /// <summary>
    /// True when the script file name sorts at or after the target migration prefix.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Cut the file name from the resource name.
    /// 2. Compare it ordinally with the prefix.
    /// </remarks>
    private static bool IsAtOrAfter(string resourceName)
    {
        var file = resourceName[(resourceName.IndexOf(ScriptMarker, StringComparison.Ordinal) + ScriptMarker.Length)..];
        return string.CompareOrdinal(file, ScriptPrefix) >= 0;
    }

    /// <summary>Applies the filtered embedded migration scripts to a database, one transaction per script, journaled like the real migrator.</summary>
    private static DbUp.Engine.DatabaseUpgradeResult Apply(string connectionString, Assembly assembly, Func<string, bool> filter) =>
        DeployChanges.To.SqlDatabase(connectionString)
            .WithScriptsEmbeddedInAssembly(assembly, filter)
            .JournalToSqlTable("dbo", "SchemaMigrationsJournal")
            .WithTransactionPerScript()
            .LogToNowhere()
            .Build()
            .PerformUpgrade();

    /// <summary>Runs one non-query SQL statement with the given parameters.</summary>
    private static void Exec(SqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    /// <summary>Runs a scalar SQL query with the given parameters and returns the first value as T.</summary>
    private static T Scalar<T>(SqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)command.ExecuteScalar()!;
    }
}
