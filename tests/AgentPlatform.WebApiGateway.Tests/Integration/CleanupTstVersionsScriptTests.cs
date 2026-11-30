// File: CleanupTstVersionsScriptTests.cs
// Proof for the "tst-" published-versions pass of scripts/dev-cleanup-test-data.ps1 and its SQL core scripts/dev-cleanup-tst-versions.sql (queue step 16, owner decision
// 2026-11-29). Two real-database tests, both on the database named by AGENTPLATFORM_TEST_DATABASE:
//   1. The script's dry run, started through powershell.exe, exits 0, reports exactly the three fixed test tenants, and changes no row (counts of the rows it would
//      delete are the same before and after).
//   2. The SQL core run in apply mode inside a transaction this test ALWAYS rolls back: tst- rows with published versions in Test Main go (children first, with the
//      guard triggers paused and enabled again), while a non-tst- row set in Test Main, a too-young tst- set in Test Main, a tst- set in Acme Corp and a tst- tool
//      pinned by a kept agent version all stay. Nothing is ever committed.
// The apply path of the script itself is never run by a test (it would delete the owner's data); the rolled-back run of the same SQL is the proof of its scope.

namespace AgentPlatform.WebApiGateway.Tests.Integration;

using System.Diagnostics;

using Microsoft.Data.SqlClient;

using Xunit;

/// <summary>Tests of the tst- published-versions cleanup (dry-run script and rolled-back SQL core).</summary>
public sealed class CleanupTstVersionsScriptTests
{
    /// <summary>
    /// Command timeout in seconds for the statements that touch the guarded tables. Test Main now holds tens of thousands of projects and thousands of workflows and runs,
    /// so the SQL core's scans and set-based deletes run well past the 30 s ADO.NET default.
    /// </summary>
    private const int CoreCommandTimeoutSeconds = 900;

    /// <summary>The three fixed test tenants as the script reports them.</summary>
    private static readonly string[] TestTenantIds =
    {
        "33333333-3333-3333-3333-000000000001",
        "33333333-3333-3333-3333-000000000002",
        "33333333-3333-3333-3333-000000000003",
    };

    /// <summary>Finds a file under the repository's scripts folder by walking up from the test binaries.</summary>
    /// <param name="fileName">The file name inside scripts.</param>
    /// <returns>The absolute path.</returns>
    /// <remarks>Steps: 1. Start at the test output folder. 2. Walk up until scripts/fileName exists. 3. Fail with a clear message at the root.</remarks>
    private static string ScriptPath(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "scripts", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("scripts/" + fileName + " not found above " + AppContext.BaseDirectory);
    }

    /// <summary>Counts the rows the script's dry run would delete (old tst- roots in the three tenants and the version rows under them), as one string.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="cutoff">The age cutoff (UTC): only rows created before it count. The caller uses the same value for the before and after counts, so rows that merely
    /// grow older than an hour while the script runs (other tests keep creating tst- rows) do not change the result.</param>
    /// <returns>A "|" joined list of counts.</returns>
    /// <remarks>Steps: 1. One SELECT of counts over the guarded tables, restricted to the three tenants, tst- names and rows created before the cutoff. 2. Return them joined.</remarks>
    private static async Task<string> CandidateCountsAsync(SqlConnection connection, DateTime cutoff)
    {
        await using var command = connection.CreateCommand();
        command.CommandTimeout = CoreCommandTimeoutSeconds;
        command.Parameters.Add(new SqlParameter("@c", System.Data.SqlDbType.DateTime2) { Value = cutoff });
        command.CommandText = @"
            SELECT CONCAT(
              (SELECT COUNT(*) FROM agents.Agents a WHERE a.TenantId LIKE '33333333-3333-3333-3333-%' AND a.Name LIKE 'tst-%' AND a.CreatedAt < @c), '|',
              (SELECT COUNT(*) FROM agents.AgentVersions v JOIN agents.Agents a ON a.AgentId = v.AgentId WHERE a.TenantId LIKE '33333333-3333-3333-3333-%' AND a.Name LIKE 'tst-%' AND a.CreatedAt < @c), '|',
              (SELECT COUNT(*) FROM agents.Tools t WHERE t.TenantId LIKE '33333333-3333-3333-3333-%' AND t.Name LIKE 'tst-%' AND t.CreatedAt < @c), '|',
              (SELECT COUNT(*) FROM agents.ToolVersions v JOIN agents.Tools t ON t.ToolId = v.ToolId WHERE t.TenantId LIKE '33333333-3333-3333-3333-%' AND t.Name LIKE 'tst-%' AND t.CreatedAt < @c), '|',
              (SELECT COUNT(*) FROM connectors.Connections c WHERE c.TenantId LIKE '33333333-3333-3333-3333-%' AND c.Name LIKE 'tst-%' AND c.CreatedAt < @c), '|',
              (SELECT COUNT(*) FROM connectors.ConnectionRevisions r JOIN connectors.Connections c ON c.ConnectionId = r.ConnectionId WHERE c.TenantId LIKE '33333333-3333-3333-3333-%' AND c.Name LIKE 'tst-%' AND c.CreatedAt < @c), '|',
              (SELECT COUNT(*) FROM connectors.ConnectorDefinitions d WHERE d.TenantId LIKE '33333333-3333-3333-3333-%' AND (d.[Key] LIKE 'tst-%' OR d.DisplayName LIKE 'tst-%') AND d.CreatedAt < @c), '|',
              (SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions v JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = v.DefinitionId WHERE d.TenantId LIKE '33333333-3333-3333-3333-%' AND (d.[Key] LIKE 'tst-%' OR d.DisplayName LIKE 'tst-%') AND d.CreatedAt < @c), '|',
              (SELECT COUNT(*) FROM registry.WorkflowDefinitions w WHERE w.TenantId LIKE '33333333-3333-3333-3333-%' AND w.Name LIKE 'tst-%' AND w.CreatedAt < @c), '|',
              (SELECT COUNT(*) FROM registry.WorkflowVersions v JOIN registry.WorkflowDefinitions w ON w.WorkflowId = v.WorkflowId WHERE w.TenantId LIKE '33333333-3333-3333-3333-%' AND w.Name LIKE 'tst-%' AND w.CreatedAt < @c))";
        return Convert.ToString(await command.ExecuteScalarAsync()) ?? string.Empty;
    }

    /// <summary>The script's dry run exits 0, names only the three test tenants in its tst- pass, and changes nothing.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Count the rows the dry run would delete.
    /// 2. Start powershell.exe on scripts/dev-cleanup-test-data.ps1 (no -Apply) against the test database; read stdout and stderr; wait up to 15 minutes.
    /// 3. Assert exit code 0; exactly three "tst-versions tenant" lines, one per fixed test tenant; no Dev Tenant, Acme or other tenant id on those lines; and the
    ///    output says it was a dry run.
    /// 4. Count again and assert the counts are equal.
    /// </remarks>
    [Fact]
    public async Task DryRun_ExitsZero_ReportsOnlyTheThreeTestTenants_AndChangesNothing()
    {
        await FixedTestData.EnsureAsync();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        var cutoff = DateTime.UtcNow.AddHours(-1);
        var before = await CandidateCountsAsync(connection, cutoff);

        var info = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-ExecutionPolicy");
        info.ArgumentList.Add("Bypass");
        info.ArgumentList.Add("-File");
        info.ArgumentList.Add(ScriptPath("dev-cleanup-test-data.ps1"));
        info.ArgumentList.Add("-Database");
        info.ArgumentList.Add(TestDatabase.Name);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(TimeSpan.FromMinutes(15)), "the dry run did not finish in 15 minutes");
        var output = await stdout;
        var errors = await stderr;

        Assert.True(process.ExitCode == 0, $"exit {process.ExitCode}\n{output}\n{errors}");
        Assert.Contains("This was a dry run", output);
        Assert.Contains("tst- versions pass (dry run)", output);
        var tenantLines = output.Split('\n').Where(l => l.StartsWith("tst-versions tenant ", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, tenantLines.Count);
        foreach (var id in TestTenantIds)
        {
            Assert.Single(tenantLines, l => l.Contains(id, StringComparison.OrdinalIgnoreCase));
        }

        Assert.All(tenantLines, l => Assert.Contains("would be deleted", l));
        Assert.DoesNotContain("11111111-1111-1111-1111-", string.Join('\n', tenantLines));
        Assert.DoesNotContain("APPLY", output.Split('\n').First(l => l.StartsWith("dev-cleanup-test-data:", StringComparison.Ordinal)));

        var after = await CandidateCountsAsync(connection, cutoff);
        Assert.Equal(before, after);
    }

    /// <summary>Identifiers of one seeded row set, used to check what stayed and what went.</summary>
    /// <param name="Tag">A short unique tag.</param>
    /// <param name="Tenant">The tenant the set lives in.</param>
    private sealed record SeedSet(string Tag, Guid Tenant)
    {
        /// <summary>The agent id.</summary>
        public Guid Agent { get; } = Guid.NewGuid();

        /// <summary>The published agent version id.</summary>
        public Guid AgentVersion { get; } = Guid.NewGuid();

        /// <summary>The tool id.</summary>
        public Guid Tool { get; } = Guid.NewGuid();

        /// <summary>The published tool version id.</summary>
        public Guid ToolVersion { get; } = Guid.NewGuid();

        /// <summary>The workflow definition id.</summary>
        public Guid Workflow { get; } = Guid.NewGuid();

        /// <summary>The workflow version id.</summary>
        public Guid WorkflowVersion { get; } = Guid.NewGuid();

        /// <summary>The connector definition id.</summary>
        public Guid Definition { get; } = Guid.NewGuid();

        /// <summary>The published definition version id.</summary>
        public Guid DefinitionVersion { get; } = Guid.NewGuid();

        /// <summary>The connection id.</summary>
        public Guid Connection { get; } = Guid.NewGuid();

        /// <summary>The active connection revision id.</summary>
        public Guid Revision { get; } = Guid.NewGuid();

        /// <summary>The (table, key column, id) triples of every row in the set, parents last.</summary>
        public IEnumerable<(string Table, string Column, Guid Id)> Rows => new[]
        {
            ("agents.AgentVersions", "AgentVersionId", AgentVersion), ("agents.ToolVersions", "ToolVersionId", ToolVersion),
            ("agents.Agents", "AgentId", Agent), ("agents.Tools", "ToolId", Tool),
            ("registry.WorkflowVersions", "WorkflowVersionId", WorkflowVersion), ("registry.WorkflowDefinitions", "WorkflowId", Workflow),
            ("connectors.ConnectionRevisions", "RevisionId", Revision), ("connectors.Connections", "ConnectionId", Connection),
            ("connectors.ConnectorDefinitionVersions", "DefinitionVersionId", DefinitionVersion), ("connectors.ConnectorDefinitions", "DefinitionId", Definition),
        };
    }

    /// <summary>Runs one non-query statement with named parameters inside the transaction.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Parameters.</param>
    /// <returns>A task that completes when the statement has run.</returns>
    private static async Task ExecAsync(SqlConnection connection, SqlTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.CommandTimeout = CoreCommandTimeoutSeconds;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Inserts one complete set (agent, tool and link, workflow, definition, connection) with published or active versions.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction (rolled back by the caller).</param>
    /// <param name="set">The ids to use.</param>
    /// <param name="namePrefix">The name prefix: "tst-" for rows the core may delete, anything else for rows it must keep.</param>
    /// <param name="hoursOld">How old to make the rows.</param>
    /// <param name="user">An existing user for the author columns.</param>
    /// <returns>A task that completes when the rows exist.</returns>
    /// <remarks>
    /// Steps: 1. Insert the roots with an explicit CreatedAt. 2. Insert versions already Published/Active (the insert guards were paused by the caller for setup).
    /// 3. Link the agent version to the tool version and point the connection at its active revision.
    /// </remarks>
    private static async Task InsertSetAsync(SqlConnection connection, SqlTransaction transaction, SeedSet set, string namePrefix, int hoursOld, Guid user)
    {
        var name = namePrefix + set.Tag;
        var key = "k" + set.Tag.Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        (string, object)[] p =
        {
            ("@T", set.Tenant), ("@U", user), ("@N", name), ("@K", key.Length > 60 ? key[..60] : key), ("@Created", DateTime.UtcNow.AddHours(-hoursOld)),
            ("@Ag", set.Agent), ("@Av", set.AgentVersion), ("@Tl", set.Tool), ("@Tv", set.ToolVersion), ("@Wf", set.Workflow), ("@Wv", set.WorkflowVersion),
            ("@Df", set.Definition), ("@Dv", set.DefinitionVersion), ("@Cn", set.Connection), ("@Rv", set.Revision),
        };
        await ExecAsync(connection, transaction, @"
            INSERT agents.Agents (AgentId, TenantId, Name, OwnerUserId, CreatedAt) VALUES (@Ag, @T, @N, @U, @Created);
            INSERT agents.AgentVersions (AgentVersionId, AgentId, VersionNumber, Status, SystemInstructions, MaxIterations, MaxContextTokens, AuthoredBy, PublishedAt, PublishedBy)
                VALUES (@Av, @Ag, 1, 'Published', N'scope proof', 5, 1000, @U, SYSUTCDATETIME(), @U);
            INSERT agents.Tools (ToolId, TenantId, Name, Description, CreatedAt) VALUES (@Tl, @T, @N, N'scope proof', @Created);
            INSERT agents.ToolVersions (ToolVersionId, ToolId, VersionNumber, Status, ConnectorType, OperationConfigJson, InputSchemaJson, SideEffect, AuthoredBy, PublishedAt, PublishedBy,
                                        CapturedToolName, CapturedToolDescription)
                VALUES (@Tv, @Tl, 1, 'Published', N'HttpApi', N'{}', N'{}', 'ReadOnly', @U, SYSUTCDATETIME(), @U, @N, N'scope proof');
            INSERT agents.AgentVersionTools (AgentVersionId, ToolVersionId) VALUES (@Av, @Tv);
            INSERT registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, CreatedAt) VALUES (@Wf, @T, @N, @U, @Created);
            INSERT registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId)
                VALUES (@Wv, @Wf, 1, N'{}', CONVERT(binary(32), 0x01), 'Promoted', @U);
            INSERT connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy, CreatedAt)
                VALUES (@Df, @T, @K, N'FakeEngine', N'generic', @N, N'http', @U, @Created);
            INSERT connectors.ConnectorDefinitionVersions (DefinitionVersionId, DefinitionId, TenantId, VersionNumber, ManifestJson, AuthoredBy, Status, PublishedBy, PublishedAt, ManifestSha256)
                VALUES (@Dv, @Df, @T, 1, N'{}', @U, N'Published', @U, SYSUTCDATETIME(), REPLICATE('a', 64));
            INSERT connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy, CreatedAt) VALUES (@Cn, @T, @Df, @N, @U, @Created);
            INSERT connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, BaseUrl, AuthoredBy, Status, ActivatedBy, ActivatedAt)
                VALUES (@Rv, @Cn, @T, 1, N'https://example.invalid', @U, N'Active', @U, SYSUTCDATETIME());
            UPDATE connectors.Connections SET ActiveRevisionId = @Rv WHERE ConnectionId = @Cn;", p);
    }

    /// <summary>Reads the two result sets of the SQL core.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="sql">The core text.</param>
    /// <param name="tenant">The tenant id parameter.</param>
    /// <param name="apply">The apply flag.</param>
    /// <param name="minAge">The age limit in minutes.</param>
    /// <returns>The rows per table, and the roots left with their names.</returns>
    /// <remarks>Steps: 1. Bind the three parameters. 2. Read set 1 into a table-to-rows map. 3. Read set 2 into (table, name, reason) triples.</remarks>
    private static async Task<(Dictionary<string, long> Rows, List<(string Tbl, string Name, string Reason)> Left)> RunCoreAsync(
        SqlConnection connection, SqlTransaction transaction, string sql, Guid tenant, bool apply, int minAge)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.CommandTimeout = CoreCommandTimeoutSeconds;
        command.Parameters.AddWithValue("@TenantId", tenant);
        command.Parameters.AddWithValue("@Apply", apply);
        command.Parameters.AddWithValue("@MinAgeMinutes", minAge);
        var rows = new Dictionary<string, long>();
        var left = new List<(string, string, string)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows[reader.GetString(1)] = reader.GetInt64(2);
        }

        await reader.NextResultAsync();
        while (await reader.ReadAsync())
        {
            left.Add((reader.GetString(0), reader.IsDBNull(2) ? string.Empty : reader.GetString(2), reader.GetString(3)));
        }

        return (rows, left);
    }

    /// <summary>Counts one row by key.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="table">The table.</param>
    /// <param name="column">The key column.</param>
    /// <param name="id">The id.</param>
    /// <returns>0 or 1.</returns>
    private static async Task<int> CountAsync(SqlConnection connection, SqlTransaction transaction, string table, string column, Guid id)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT COUNT(*) FROM {table} WHERE {column} = @Id";
        command.Parameters.AddWithValue("@Id", id);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// The SQL core, applied inside a transaction that is always rolled back, removes the tst- published rows of Test Main and leaves every other row, and every trigger is
    /// enabled again afterwards.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Begin a transaction on the test database; everything below happens in it and it is rolled back in a finally block.
    /// 2. Pause the platform's guard triggers (setup only) and insert: set A (tst-, 3 hours old, Test Main) = must go; set B (no tst- prefix, Test Main) = must stay;
    ///    set C (tst-, 3 hours old, Acme Corp) = must stay; set D (tst-, created now, Test Main) = must stay (too young); then a tst- tool pinned by a kept agent version
    ///    (set E: the tool is in Test Main, the pinning agent is not tst-) = must stay and be reported. Re-enable every trigger.
    /// 3. Run the core as a dry run (age 60) and then in apply mode; the apply row counts equal the dry-run counts.
    /// 4. Assert set A is gone, B, C, D and the pinned tool stay, the report names the pinned tool, no trigger is disabled, and Acme as the tenant is refused (50900).
    /// 5. Roll back.
    /// </remarks>
    [Fact]
    public async Task SqlCore_Apply_RemovesTstRowsInTestMain_AndLeavesEverythingElse_InARolledBackTransaction()
    {
        await FixedTestData.EnsureAsync();
        var core = await File.ReadAllTextAsync(ScriptPath("dev-cleanup-tst-versions.sql"));
        var tag = Guid.NewGuid().ToString("N")[..10];
        var a = new SeedSet("a" + tag, FixedTestData.TestMain);
        var b = new SeedSet("b" + tag, FixedTestData.TestMain);
        var c = new SeedSet("c" + tag, FixedTestData.AcmeCorp);
        var d = new SeedSet("d" + tag, FixedTestData.TestMain);
        var e = new SeedSet("e" + tag, FixedTestData.TestMain);
        var keeperAgent = Guid.NewGuid();
        var keeperAgentVersion = Guid.NewGuid();

        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        try
        {
            // Setup: pause every guard trigger of the agents and connectors schemas so rows can be inserted already Published/Active, then restore them all.
            const string toggle = @"
                DECLARE @s nvarchar(max) = N'';
                SELECT @s += N'" + "{0}" + @" TRIGGER ' + QUOTENAME(OBJECT_SCHEMA_NAME(t.parent_id)) + N'.' + QUOTENAME(t.name) + N' ON ' + QUOTENAME(OBJECT_SCHEMA_NAME(t.parent_id)) + N'.' + QUOTENAME(OBJECT_NAME(t.parent_id)) + N';'
                FROM sys.triggers t WHERE t.parent_class = 1 AND OBJECT_SCHEMA_NAME(t.parent_id) IN (N'agents', N'connectors') AND t.is_disabled = {1};
                EXEC (@s);";
            await ExecAsync(connection, transaction, string.Format(toggle, "DISABLE", 0));
            await InsertSetAsync(connection, transaction, a, "tst-", 3, FixedTestData.Users.MainAdmin);
            await InsertSetAsync(connection, transaction, b, "keep-", 3, FixedTestData.Users.MainAdmin);
            await InsertSetAsync(connection, transaction, c, "tst-", 3, FixedTestData.Users.AcmeAdmin);
            await InsertSetAsync(connection, transaction, d, "tst-", 0, FixedTestData.Users.MainAdmin);
            await InsertSetAsync(connection, transaction, e, "tst-", 3, FixedTestData.Users.MainAdmin);
            // Set E's agent version is kept (its agent is not tst-): move the link of set E's tool version to a kept agent, and delete set E's own agent side except the tool.
            await ExecAsync(connection, transaction, @"
                DELETE FROM agents.AgentVersionTools WHERE ToolVersionId = @Tv;
                INSERT agents.Agents (AgentId, TenantId, Name, OwnerUserId, CreatedAt) VALUES (@Ka, @T, @Kn, @U, DATEADD(HOUR, -3, SYSUTCDATETIME()));
                INSERT agents.AgentVersions (AgentVersionId, AgentId, VersionNumber, Status, SystemInstructions, MaxIterations, MaxContextTokens, AuthoredBy, PublishedAt, PublishedBy)
                    VALUES (@Kv, @Ka, 1, 'Published', N'keeper', 5, 1000, @U, SYSUTCDATETIME(), @U);
                INSERT agents.AgentVersionTools (AgentVersionId, ToolVersionId) VALUES (@Kv, @Tv);",
                ("@Tv", e.ToolVersion), ("@Ka", keeperAgent), ("@Kv", keeperAgentVersion), ("@T", FixedTestData.TestMain), ("@U", FixedTestData.Users.MainAdmin), ("@Kn", "keep-agent-" + tag));
            await ExecAsync(connection, transaction, string.Format(toggle, "ENABLE", 1));

            // Dry run first, then apply: same counts.
            var dry = await RunCoreAsync(connection, transaction, core, FixedTestData.TestMain, apply: false, minAge: 60);
            Assert.True(dry.Rows["agents.AgentVersions"] >= 1, "the dry run must see set A's agent version");
            Assert.Equal(1, await CountAsync(connection, transaction, "agents.AgentVersions", "AgentVersionId", a.AgentVersion));
            var applied = await RunCoreAsync(connection, transaction, core, FixedTestData.TestMain, apply: true, minAge: 60);
            Assert.Equal(dry.Rows, applied.Rows);

            foreach (var (table, column, id) in a.Rows)
            {
                Assert.True(0 == await CountAsync(connection, transaction, table, column, id), $"set A row in {table} should be gone");
            }

            foreach (var (name, set) in new[] { ("B (no tst- prefix)", b), ("C (Acme Corp)", c), ("D (too young)", d) })
            {
                foreach (var (table, column, id) in set.Rows)
                {
                    Assert.True(1 == await CountAsync(connection, transaction, table, column, id), $"set {name} row in {table} must stay");
                }
            }

            // Set E: the tool and its version stay (pinned by a kept agent version), the rest of set E (workflow, definition, connection) is removed.
            Assert.Equal(1, await CountAsync(connection, transaction, "agents.ToolVersions", "ToolVersionId", e.ToolVersion));
            Assert.Equal(1, await CountAsync(connection, transaction, "agents.Tools", "ToolId", e.Tool));
            Assert.Equal(1, await CountAsync(connection, transaction, "agents.AgentVersions", "AgentVersionId", keeperAgentVersion));
            Assert.Equal(0, await CountAsync(connection, transaction, "registry.WorkflowDefinitions", "WorkflowId", e.Workflow));
            Assert.Equal(0, await CountAsync(connection, transaction, "connectors.Connections", "ConnectionId", e.Connection));
            Assert.Contains(applied.Left, l => l.Tbl == "agents.Tools" && l.Name == "tst-" + e.Tag);
            Assert.DoesNotContain(applied.Left, l => l.Tbl == "unexpected-referencer");

            // Every guard trigger is enabled again inside the same transaction.
            await using (var check = connection.CreateCommand())
            {
                check.Transaction = transaction;
                check.CommandText = "SELECT COUNT(*) FROM sys.triggers WHERE is_disabled = 1";
                Assert.Equal(0, (int)(await check.ExecuteScalarAsync())!);
            }

            // Another tenant is refused with THROW 50900 (Acme Corp), before anything is read or changed. XACT_ABORT ON ends the transaction, so this is the last step.
            var refused = await Assert.ThrowsAsync<SqlException>(() => RunCoreAsync(connection, transaction, core, FixedTestData.AcmeCorp, apply: true, minAge: 60));
            Assert.Equal(50900, refused.Number);
        }
        finally
        {
            try
            {
                await transaction.RollbackAsync();
            }
            catch (InvalidOperationException)
            {
                // The transaction was already ended by the server (the refused run with XACT_ABORT ON); nothing is committed either way.
            }
        }

        // After the rollback none of the rows exist and nothing was committed.
        await using var verify = new SqlConnection(TestDatabase.ConnectionString());
        await verify.OpenAsync();
        await using var command = verify.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM agents.Agents WHERE AgentId IN (@A, @B, @C, @D)";
        command.Parameters.AddWithValue("@A", a.Agent);
        command.Parameters.AddWithValue("@B", b.Agent);
        command.Parameters.AddWithValue("@C", c.Agent);
        command.Parameters.AddWithValue("@D", d.Agent);
        Assert.Equal(0, (int)(await command.ExecuteScalarAsync())!);
    }
}
