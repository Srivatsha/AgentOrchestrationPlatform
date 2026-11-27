// File: RelationalQueryTestSchemaTests.cs
// build-project-connections-b B1: proves migration 0072 in SQL Server itself (SE-B08). The QueryTest job kind, connectors.RelationalQueryTestPayloads with its CHECKs, the tenant-composite
// foreign key, the rules trigger (retained record immutable, sample values only to NULL, no result while Pending), JobKind immutable and denied to both restricted roles, and the DENY grants
// per principal. Principals are database users WITHOUT LOGIN made members of app_role plus runner_restrictions (Runner) or platform_api_restrictions (Platform API) and impersonated with
// EXECUTE AS USER; the test connection is the database owner and bypasses DENYs. Each test builds its own tenant and connection and removes only the job and payload rows it inserted.

using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorFrameworkSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ProjectLinkTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Integration tests for the tables, constraints, trigger and grants of migration 0072.</summary>
public sealed class RelationalQueryTestSchemaTests
{
    private const int PermissionDenied = 229;
    private const int ColumnPermissionDenied = 230;
    private const string Payloads = "connectors.RelationalQueryTestPayloads";
    private const string Jobs = "connectors.RelationalIntrospectionJobs";
    private static readonly string Sha = new('a', 64);

    private static readonly string[] Runner = { "app_role", "runner_restrictions" };
    private static readonly string[] PlatformApi = { "app_role", "platform_api_restrictions" };

    /// <summary>One arranged QueryTest job.</summary>
    private sealed record Arranged(LinkWorld W, Guid Connection, Guid Job);

    /// <summary>Runs <paramref name="body"/> with a fresh user without login in the given roles, then drops it.</summary>
    /// <param name="roles">Roles to join.</param>
    /// <param name="body">Receives the user name.</param>
    /// <remarks>Steps: (1) create the user; (2) add to roles; (3) run the body; (4) always drop memberships and the user.</remarks>
    private static async Task WithUserAsync(string[] roles, Func<string, Task> body)
    {
        var user = "t_qt_" + Guid.NewGuid().ToString("N")[..12];
        await ExecAsync($"CREATE USER [{user}] WITHOUT LOGIN;");
        try
        {
            foreach (var role in roles)
            {
                await ExecAsync($"ALTER ROLE [{role}] ADD MEMBER [{user}];");
            }

            await body(user);
        }
        finally
        {
            foreach (var role in roles)
            {
                await ExecAsync($"ALTER ROLE [{role}] DROP MEMBER [{user}];");
            }

            await ExecAsync($"DROP USER [{user}];");
        }
    }

    /// <summary>Executes a batch as the user inside a transaction that is always rolled back.</summary>
    private static Task AsUserAsync(string user, string sql, params (string Name, object? Value)[] parameters) =>
        ExecAsync(
            $"EXECUTE AS USER = '{user}'; BEGIN TRY BEGIN TRANSACTION; {sql} ROLLBACK; END TRY BEGIN CATCH IF @@TRANCOUNT > 0 ROLLBACK; REVERT; THROW; END CATCH; REVERT;",
            parameters);

    /// <summary>Asserts the statement is refused for the user with a permission error (229 or 230).</summary>
    private static async Task DeniedAsync(string user, string sql, params (string Name, object? Value)[] parameters)
    {
        var error = await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(user, sql, parameters));
        Assert.True(error.Number is PermissionDenied or ColumnPermissionDenied, $"expected 229/230 but got {error.Number}: {error.Message} | {sql}");
    }

    /// <summary>Inserts a job of the given kind (as the owner) on a fresh connection; the revision is the connection's only one.</summary>
    /// <param name="w">The world.</param>
    /// <param name="connection">The connection.</param>
    /// <param name="kind">Job kind.</param>
    /// <returns>The job id.</returns>
    private static async Task<Guid> InsertJobAsync(LinkWorld w, Guid connection, string kind)
    {
        var job = Guid.NewGuid();
        await ExecAsync(
            $"INSERT INTO {Jobs} (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind) SELECT @J, @T, @C, RevisionId, @U, @K FROM connectors.ConnectionRevisions WHERE ConnectionId = @C;",
            ("@J", job), ("@T", w.TenantId), ("@C", connection), ("@U", w.Maker), ("@K", kind));
        return job;
    }

    /// <summary>The SQL of a payload insert (parameters: @J job, @T tenant).</summary>
    private static readonly string InsertPayloadSql =
        $"INSERT INTO {Payloads} (JobId, TenantId, QueryText, QueryTextSha256, ParametersJson, SampleValuesJson) VALUES (@J, @T, N'SELECT 1 AS x', '{Sha}', N'[]', N'[\"1\"]');";

    /// <summary>Creates a world, a connection, a Pending QueryTest job and its payload (as the owner).</summary>
    /// <returns>The arranged ids.</returns>
    private static async Task<Arranged> ArrangeAsync()
    {
        var w = await NewWorldAsync();
        var c = await NewConnectionWithPairAsync(w, null, null);
        var j = await InsertJobAsync(w, c, "QueryTest");
        await ExecAsync(InsertPayloadSql, ("@J", j), ("@T", w.TenantId));
        return new Arranged(w, c, j);
    }

    /// <summary>Moves the job to Running (as a Runner claim would).</summary>
    private static Task ClaimAsync(Guid job) =>
        ExecAsync($"UPDATE {Jobs} SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'test' WHERE JobId = @J;", ("@J", job));

    /// <summary>Removes the payload and the job the test inserted.</summary>
    private static async Task CleanAsync(Guid job)
    {
        await ExecAsync($"DELETE FROM {Payloads} WHERE JobId = @J; DELETE FROM {Jobs} WHERE JobId = @J;", ("@J", job));
    }

    /// <summary>The kind exists in the reference table, so a QueryTest job can be inserted and a made-up kind is refused by the foreign key.</summary>
    [Fact]
    public async Task QueryTestKind_IsReferenceData()
    {
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM ref.RelationalJobKindCodes WHERE JobKind = N'QueryTest';"));
        var w = await NewWorldAsync();
        var c = await NewConnectionWithPairAsync(w, null, null);
        Assert.Equal(547, (await FailsAsync(
            $"INSERT INTO {Jobs} (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind) SELECT NEWID(), @T, @C, RevisionId, @U, N'Nonsense' FROM connectors.ConnectionRevisions WHERE ConnectionId = @C;",
            ("@T", w.TenantId), ("@C", c), ("@U", w.Maker))).Number);
        var job = await InsertJobAsync(w, c, "QueryTest");
        await CleanAsync(job);
    }

    /// <summary>The kind-fields CHECK: a QueryTest job with counts, or (after completion) a proposal or warning codes, is refused.</summary>
    [Fact]
    public async Task KindFieldsCheck_RefusesProposalCountsAndWarningsOnAQueryTestJob()
    {
        var a = await ArrangeAsync();
        try
        {
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET ObjectCount = 1 WHERE JobId = @J;", ("@J", a.Job))).Number);
            await ClaimAsync(a.Job);
            const string complete = "Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK'";
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET {complete}, ProposalJson = N'{{}}' WHERE JobId = @J;", ("@J", a.Job))).Number);
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET {complete}, ColumnCount = 2 WHERE JobId = @J;", ("@J", a.Job))).Number);
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET {complete}, WarningCodes = N'LOGIN_CAN_WRITE' WHERE JobId = @J;", ("@J", a.Job))).Number);
            await ExecAsync($"UPDATE {Jobs} SET {complete}, ElapsedMs = 5 WHERE JobId = @J;", ("@J", a.Job));
        }
        finally
        {
            await CleanAsync(a.Job);
        }
    }

    /// <summary>The existing kinds keep their rules after the CHECK was rewritten.</summary>
    [Fact]
    public async Task KindFieldsCheck_KeepsTheTestAndIntrospectionRules()
    {
        var w = await NewWorldAsync();
        var test = await InsertJobAsync(w, await NewConnectionWithPairAsync(w, null, null), "Test");
        var introspection = await InsertJobAsync(w, await NewConnectionWithPairAsync(w, null, null), "Introspection");
        try
        {
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET ObjectCount = 1 WHERE JobId = @J;", ("@J", test))).Number);
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET WarningCodes = N'X' WHERE JobId = @J;", ("@J", introspection))).Number);
        }
        finally
        {
            await CleanAsync(test);
            await CleanAsync(introspection);
        }
    }

    /// <summary>The payload CHECKs: hash format and length, ISJSON on all three JSON columns, the size caps, and the query length.</summary>
    [Fact]
    public async Task PayloadChecks_RefuseBadHashJsonAndSizes()
    {
        var w = await NewWorldAsync();
        var c = await NewConnectionWithPairAsync(w, null, null);
        var job = await InsertJobAsync(w, c, "QueryTest");
        try
        {
            const string insert = $"INSERT INTO {Payloads} (JobId, TenantId, QueryText, QueryTextSha256, ParametersJson, SampleValuesJson, ResultJson) VALUES (@J, @T, @Q, @H, @P, @S, NULL);";
            (string, object?)[] Args(string q, string h, string p, string? s) =>
                new (string, object?)[] { ("@J", job), ("@T", w.TenantId), ("@Q", q), ("@H", h), ("@P", p), ("@S", s) };

            Assert.Equal(547, (await FailsAsync(insert, Args("SELECT 1", new string('A', 64), "[]", null))).Number); // upper case
            Assert.Equal(547, (await FailsAsync(insert, Args("SELECT 1", new string('a', 63) + "g", "[]", null))).Number); // not hex
            Assert.Equal(547, (await FailsAsync(insert, Args("SELECT 1", new string('a', 63), "[]", null))).Number); // short
            Assert.Equal(547, (await FailsAsync(insert, Args("SELECT 1", Sha, "not json", null))).Number);
            Assert.Equal(547, (await FailsAsync(insert, Args("SELECT 1", Sha, "[]", "not json"))).Number);
            Assert.Equal(547, (await FailsAsync(insert, Args("SELECT 1", Sha, "[\"" + new string('x', 17000) + "\"]", null))).Number); // over 16 K characters
            Assert.Equal(547, (await FailsAsync(insert, Args("", Sha, "[]", null))).Number);
            Assert.Equal(547, (await FailsAsync(insert, Args(new string('q', 8001), Sha, "[]", null))).Number);
            await ExecAsync(insert, Args(new string('q', 8000), Sha, "[]", null)); // the limit itself is allowed
            await ClaimAsync(job);
            Assert.Equal(547, (await FailsAsync($"UPDATE {Payloads} SET ResultJson = N'nope' WHERE JobId = @J;", ("@J", job))).Number);
            Assert.Equal(547, (await FailsAsync($"UPDATE {Payloads} SET ResultJson = N'[\"' + REPLICATE(CAST(N'x' AS NVARCHAR(MAX)), 270000) + N'\"]' WHERE JobId = @J;", ("@J", job))).Number); // over 256 K characters
            await ExecAsync($"UPDATE {Payloads} SET ResultJson = N'{{\"columns\":[],\"rows\":[],\"warnings\":[\"LOGIN_CAN_WRITE\"]}}' WHERE JobId = @J;", ("@J", job));
        }
        finally
        {
            await CleanAsync(job);
        }
    }

    /// <summary>SE-B08 tenant match: a payload whose TenantId differs from its job's is refused by the composite foreign key, and a payload of a non-QueryTest job by the rules trigger.</summary>
    [Fact]
    public async Task CompositeForeignKey_RefusesAPayloadOfAnotherTenant()
    {
        var w = await NewWorldAsync();
        var other = await CreateTenantAsync();
        var c = await NewConnectionWithPairAsync(w, null, null);
        var job = await InsertJobAsync(w, c, "QueryTest");
        var testJob = await InsertJobAsync(w, await NewConnectionWithPairAsync(w, null, null), "Test");
        try
        {
            Assert.Equal(547, (await FailsAsync(InsertPayloadSql, ("@J", job), ("@T", other))).Number);
            Assert.Equal(50550, (await FailsAsync(InsertPayloadSql, ("@J", testJob), ("@T", w.TenantId))).Number);
            await ExecAsync(InsertPayloadSql, ("@J", job), ("@T", w.TenantId));
        }
        finally
        {
            await CleanAsync(job);
            await CleanAsync(testJob);
        }
    }

    /// <summary>SE-B08 trigger: the retained record never changes, whoever writes (the owner here).</summary>
    [Fact]
    public async Task Trigger_RefusesChangesToTheRetainedRecord()
    {
        var a = await ArrangeAsync();
        try
        {
            await ClaimAsync(a.Job);
            Assert.Equal(50551, (await FailsAsync($"UPDATE {Payloads} SET QueryText = N'SELECT 2' WHERE JobId = @J;", ("@J", a.Job))).Number);
            Assert.Equal(50551, (await FailsAsync($"UPDATE {Payloads} SET QueryTextSha256 = '{new string('b', 64)}' WHERE JobId = @J;", ("@J", a.Job))).Number);
            Assert.Equal(50551, (await FailsAsync($"UPDATE {Payloads} SET ParametersJson = N'[1]' WHERE JobId = @J;", ("@J", a.Job))).Number);
            Assert.Equal(547, (await FailsAsync($"UPDATE {Payloads} SET TenantId = NEWID() WHERE JobId = @J;", ("@J", a.Job))).Number); // the composite foreign key answers first
            Assert.Equal(547, (await FailsAsync($"UPDATE {Payloads} SET JobId = NEWID() WHERE JobId = @J;", ("@J", a.Job))).Number);
            Assert.Equal("SELECT 1 AS x", await TextAsync($"SELECT QueryText FROM {Payloads} WHERE JobId = @J;", a.Job));
        }
        finally
        {
            await CleanAsync(a.Job);
        }
    }

    /// <summary>SE-B08 trigger: sample values may go to NULL but never from NULL back to a value.</summary>
    [Fact]
    public async Task Trigger_AllowsSampleValuesOnlyToNull()
    {
        var a = await ArrangeAsync();
        try
        {
            await ClaimAsync(a.Job);
            await ExecAsync($"UPDATE {Payloads} SET SampleValuesJson = N'[\"2\"]' WHERE JobId = @J;", ("@J", a.Job)); // value -> value is not NULL -> value
            await ExecAsync($"UPDATE {Payloads} SET SampleValuesJson = NULL WHERE JobId = @J;", ("@J", a.Job));
            Assert.Equal(50552, (await FailsAsync($"UPDATE {Payloads} SET SampleValuesJson = N'[\"3\"]' WHERE JobId = @J;", ("@J", a.Job))).Number);
            Assert.Equal(1, await ScalarAsync($"SELECT COUNT(*) FROM {Payloads} WHERE JobId = @J AND SampleValuesJson IS NULL;", ("@J", a.Job)));
        }
        finally
        {
            await CleanAsync(a.Job);
        }
    }

    /// <summary>SE-B08 trigger: a result cannot be written (or inserted) while the job is Pending; it can once the job is claimed.</summary>
    [Fact]
    public async Task Trigger_RefusesAResultWhileTheJobIsPending()
    {
        var a = await ArrangeAsync();
        try
        {
            Assert.Equal(50552, (await FailsAsync($"UPDATE {Payloads} SET ResultJson = N'{{}}', ResultPurgeAfter = SYSUTCDATETIME() WHERE JobId = @J;", ("@J", a.Job))).Number);
            var second = await InsertJobAsync(a.W, await NewConnectionWithPairAsync(a.W, null, null), "QueryTest");
            try
            {
                Assert.Equal(50552, (await FailsAsync(
                    $"INSERT INTO {Payloads} (JobId, TenantId, QueryText, QueryTextSha256, ParametersJson, ResultJson) VALUES (@J, @T, N'SELECT 1', '{Sha}', N'[]', N'{{}}');",
                    ("@J", second), ("@T", a.W.TenantId))).Number);
            }
            finally
            {
                await CleanAsync(second);
            }

            await ClaimAsync(a.Job);
            await ExecAsync($"UPDATE {Payloads} SET ResultJson = N'{{}}', ResultPurgeAfter = SYSUTCDATETIME() WHERE JobId = @J;", ("@J", a.Job));
        }
        finally
        {
            await CleanAsync(a.Job);
        }
    }

    /// <summary>SE-B08: JobKind cannot change after the insert (trigger, as the owner), and a job that has a payload cannot be deleted.</summary>
    [Fact]
    public async Task JobKind_IsImmutable_AndAJobWithAPayloadIsNotDeletable()
    {
        var a = await ArrangeAsync();
        try
        {
            Assert.Equal(50473, (await FailsAsync($"UPDATE {Jobs} SET JobKind = N'Test' WHERE JobId = @J;", ("@J", a.Job))).Number);
            Assert.Equal(50473, (await FailsAsync($"UPDATE {Jobs} SET JobKind = N'Introspection' WHERE JobId = @J;", ("@J", a.Job))).Number);
            Assert.Equal(547, (await FailsAsync($"DELETE FROM {Jobs} WHERE JobId = @J;", ("@J", a.Job))).Number);
        }
        finally
        {
            await CleanAsync(a.Job);
        }
    }

    /// <summary>SE-B08 Runner grants: cannot update JobKind, QueryText (or the other retained columns), cannot insert or delete a payload; can still claim, clear samples and write the result.</summary>
    [Fact]
    public async Task Runner_CannotChangeKindOrTheRecord_NorInsertOrDeleteAPayload()
    {
        var a = await ArrangeAsync();
        try
        {
            await ClaimAsync(a.Job);
            await WithUserAsync(Runner, async user =>
            {
                var p = new (string, object?)[] { ("@J", a.Job), ("@T", a.W.TenantId) };
                await DeniedAsync(user, $"UPDATE {Jobs} SET JobKind = N'Introspection' WHERE JobId = @J;", p);
                await DeniedAsync(user, $"UPDATE {Payloads} SET QueryText = N'SELECT 2' WHERE JobId = @J;", p);
                await DeniedAsync(user, $"UPDATE {Payloads} SET QueryTextSha256 = '{new string('b', 64)}' WHERE JobId = @J;", p);
                await DeniedAsync(user, $"UPDATE {Payloads} SET ParametersJson = N'[1]' WHERE JobId = @J;", p);
                await DeniedAsync(user, $"UPDATE {Payloads} SET TenantId = @T WHERE JobId = @J;", p);
                await DeniedAsync(user, $"DELETE FROM {Payloads} WHERE JobId = @J;", p);
                await DeniedAsync(user, InsertPayloadSql.Replace("VALUES (@J,", "VALUES (NEWID(),"), p);

                // what the Runner does own: clear the samples, write the result and its purge time
                await AsUserAsync(user, $"UPDATE {Payloads} SET SampleValuesJson = NULL WHERE JobId = @J; UPDATE {Payloads} SET ResultJson = N'{{}}', ResultPurgeAfter = SYSUTCDATETIME() WHERE JobId = @J;", p);
            });
        }
        finally
        {
            await CleanAsync(a.Job);
        }
    }

    /// <summary>SE-B08 Platform API grants: cannot write ResultJson, SampleValuesJson or ResultPurgeAfter, cannot delete a payload, cannot update JobKind; can insert a payload with its job.</summary>
    [Fact]
    public async Task PlatformApi_CannotWriteResultsOrDelete_ButCanInsert()
    {
        var a = await ArrangeAsync();
        try
        {
            await ClaimAsync(a.Job);
            var spare = await NewConnectionWithPairAsync(a.W, null, null);
            await WithUserAsync(PlatformApi, async user =>
            {
                var p = new (string, object?)[] { ("@J", a.Job), ("@T", a.W.TenantId) };
                await DeniedAsync(user, $"UPDATE {Payloads} SET ResultJson = N'{{}}' WHERE JobId = @J;", p);
                await DeniedAsync(user, $"UPDATE {Payloads} SET ResultPurgeAfter = SYSUTCDATETIME() WHERE JobId = @J;", p);
                await DeniedAsync(user, $"UPDATE {Payloads} SET SampleValuesJson = NULL WHERE JobId = @J;", p);
                await DeniedAsync(user, $"DELETE FROM {Payloads} WHERE JobId = @J;", p);
                await DeniedAsync(user, $"UPDATE {Jobs} SET JobKind = N'Test' WHERE JobId = @J;", p);

                // the Platform API inserts job and payload together (one transaction, job first); rolled back here
                var fresh = Guid.NewGuid();
                await AsUserAsync(
                    user,
                    $"INSERT INTO {Jobs} (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind) SELECT @F, @T, ConnectionId, RevisionId, @U, N'QueryTest' FROM connectors.ConnectionRevisions WHERE ConnectionId = @C; "
                    + InsertPayloadSql.Replace("VALUES (@J,", "VALUES (@F,"),
                    ("@F", fresh), ("@T", a.W.TenantId), ("@C", spare), ("@U", a.W.Maker));
            });
        }
        finally
        {
            await CleanAsync(a.Job);
        }
    }

    // ------------------------------------------------------------------ migration 0073: the tested-target hash (SE-B11)

    /// <summary>0073: only a Test job may carry TestedTargetSha256, and only 64 lower-case hex characters (binary collation): other kinds, upper case and a short value are refused by the CHECKs.</summary>
    [Fact]
    public async Task TestedTargetSha256_IsOnlyForATestJob_AndLowerHex()
    {
        var w = await NewWorldAsync();
        var c = await NewConnectionWithPairAsync(w, null, null);
        var test = await InsertJobAsync(w, c, "Test");
        try
        {
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET TestedTargetSha256 = '{new string('A', 64)}' WHERE JobId = @J;", ("@J", test))).Number);
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET TestedTargetSha256 = '{new string('a', 63)}' WHERE JobId = @J;", ("@J", test))).Number);
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET TestedTargetSha256 = '{new string('g', 64)}' WHERE JobId = @J;", ("@J", test))).Number);
            await ExecAsync($"UPDATE {Jobs} SET TestedTargetSha256 = '{Sha}' WHERE JobId = @J;", ("@J", test));
            await CleanAsync(test);

            var queryTest = await InsertJobAsync(w, c, "QueryTest");
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET TestedTargetSha256 = '{Sha}' WHERE JobId = @J;", ("@J", queryTest))).Number);
            await CleanAsync(queryTest);
            var introspection = await InsertJobAsync(w, c, "Introspection");
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET TestedTargetSha256 = '{Sha}' WHERE JobId = @J;", ("@J", introspection))).Number);
            await CleanAsync(introspection);
        }
        finally
        {
            await ExecAsync($"DELETE FROM {Jobs} WHERE ConnectionId = @C;", ("@C", c));
        }
    }

    /// <summary>0073: the hash goes NULL to value once (50553): it cannot change or be cleared, and no job can be inserted carrying one.</summary>
    [Fact]
    public async Task TestedTargetSha256_GoesNullToValueOnce()
    {
        var w = await NewWorldAsync();
        var c = await NewConnectionWithPairAsync(w, null, null);
        try
        {
            Assert.Equal(50553, (await FailsAsync(
                $"INSERT INTO {Jobs} (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind, TestedTargetSha256) SELECT NEWID(), @T, @C, RevisionId, @U, N'Test', '{Sha}' FROM connectors.ConnectionRevisions WHERE ConnectionId = @C;",
                ("@T", w.TenantId), ("@C", c), ("@U", w.Maker))).Number);
            var test = await InsertJobAsync(w, c, "Test");
            await ExecAsync($"UPDATE {Jobs} SET TestedTargetSha256 = '{Sha}' WHERE JobId = @J;", ("@J", test));
            Assert.Equal(50553, (await FailsAsync($"UPDATE {Jobs} SET TestedTargetSha256 = '{new string('b', 64)}' WHERE JobId = @J;", ("@J", test))).Number);
            Assert.Equal(50553, (await FailsAsync($"UPDATE {Jobs} SET TestedTargetSha256 = NULL WHERE JobId = @J;", ("@J", test))).Number);
            await ExecAsync($"UPDATE {Jobs} SET ElapsedMs = 4 WHERE JobId = @J;", ("@J", test)); // other columns of the same row still update (the column is untouched)
        }
        finally
        {
            await ExecAsync($"DELETE FROM {Jobs} WHERE ConnectionId = @C;", ("@C", c));
        }
    }

    /// <summary>0073 grants: the Runner may set TestedTargetSha256 on its Test job; the Platform API may not update it (an insert carrying a value is refused by the trigger for every principal, proved above as the owner).</summary>
    [Fact]
    public async Task TestedTargetSha256_RunnerMaySet_PlatformApiMayNot()
    {
        var w = await NewWorldAsync();
        var c = await NewConnectionWithPairAsync(w, null, null);
        var test = await InsertJobAsync(w, c, "Test");
        try
        {
            await WithUserAsync(Runner, user => AsUserAsync(user, $"UPDATE {Jobs} SET TestedTargetSha256 = '{Sha}' WHERE JobId = @J;", ("@J", test)));
            await WithUserAsync(PlatformApi, async user =>
            {
                await DeniedAsync(user, $"UPDATE {Jobs} SET TestedTargetSha256 = '{Sha}' WHERE JobId = @J;", ("@J", test));
            });
        }
        finally
        {
            await ExecAsync($"DELETE FROM {Jobs} WHERE ConnectionId = @C;", ("@C", c));
        }
    }

    /// <summary>Reads one text value for a job.</summary>
    private static async Task<string?> TextAsync(string sql, Guid job)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@J", job);
        return (await command.ExecuteScalarAsync()) as string;
    }
}
