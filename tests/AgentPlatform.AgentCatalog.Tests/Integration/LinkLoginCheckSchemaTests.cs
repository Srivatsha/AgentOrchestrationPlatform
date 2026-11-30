// File: LinkLoginCheckSchemaTests.cs
// build-project-connections-b (owner-requested extra revision): proves migration 0074 in SQL Server itself. The LinkLoginCheck job kind, connectors.RelationalIntrospectionJobs.LinkRevisionId
// (required exactly for that kind), its tenant-matched foreign key, the insert trigger (link of the job's connection, revision with a pair), LinkRevisionId immutable and denied to both restricted
// roles, WarningCodes allowed but no proposal or counts, and TestedTargetSha256 settable once on a LinkLoginCheck job by the Runner only. Principals are database users WITHOUT LOGIN in app_role
// plus runner_restrictions or platform_api_restrictions, impersonated with EXECUTE AS USER. Each test builds its own tenant and connections and removes only the job rows it inserted.

using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorFrameworkSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ProjectLinkTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Integration tests for the column, constraints, triggers, index and grants of migration 0074.</summary>
public sealed class LinkLoginCheckSchemaTests
{
    private const int PermissionDenied = 229;
    private const int ColumnPermissionDenied = 230;
    private const string Jobs = "connectors.RelationalIntrospectionJobs";
    private const string Kind = "LinkLoginCheck";
    private static readonly string Sha = new('a', 64);

    private static readonly string[] Runner = { "app_role", "runner_restrictions" };
    private static readonly string[] PlatformApi = { "app_role", "platform_api_restrictions" };

    /// <summary>One arranged world: a connection with a link revision that has a pair, and a revision of the same link without one is built on demand.</summary>
    private sealed record Arranged(LinkWorld W, Guid Connection, Guid Link, Guid Revision);

    /// <summary>Creates a world, an Active connection, a link in project A and a Pending link revision with a frozen pair (as the owner).</summary>
    /// <returns>The arranged ids.</returns>
    private static async Task<Arranged> ArrangeAsync()
    {
        var w = await NewWorldAsync();
        var c = await NewConnectionWithPairAsync(w, null, null);
        var link = await NewLinkAsync(w, c, w.ProjectA);
        var asset = await NewCredentialAssetAsync(w.TenantId, null, "Relational", FixedTestData.UniqueName("scope"));
        var pair = await RowAsync(asset);
        var revision = await NewPendingRevisionAsync(w, link, 1, asset, pair.Item1, pair.Item2);
        return new Arranged(w, c, link, revision);
    }

    /// <summary>Reads the pair of a credential asset.</summary>
    private static async Task<(string, string)> RowAsync(Guid asset)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CredentialTargetType, CredentialScopeName FROM assets.Assets WHERE AssetId = @A;";
        command.Parameters.AddWithValue("@A", asset);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetString(0), reader.GetString(1));
    }

    /// <summary>The SQL of a job insert on the connection's only revision (parameters: @J job, @T tenant, @C connection, @U requester, @K kind, @L link revision or NULL).</summary>
    private const string InsertSql =
        $"INSERT INTO {Jobs} (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind, LinkRevisionId) SELECT @J, @T, @C, RevisionId, @U, @K, @L FROM connectors.ConnectionRevisions WHERE ConnectionId = @C;";

    /// <summary>Inserts a job (as the owner) and returns its id.</summary>
    private static async Task<Guid> InsertJobAsync(LinkWorld w, Guid connection, string kind, Guid? linkRevision)
    {
        var job = Guid.NewGuid();
        await ExecAsync(InsertSql, ("@J", job), ("@T", w.TenantId), ("@C", connection), ("@U", w.Maker), ("@K", kind), ("@L", linkRevision));
        return job;
    }

    /// <summary>The parameters of <see cref="InsertSql"/>.</summary>
    private static (string, object?)[] InsertArgs(LinkWorld w, Guid connection, string kind, Guid? linkRevision, Guid? job = null) =>
        new (string, object?)[] { ("@J", job ?? Guid.NewGuid()), ("@T", w.TenantId), ("@C", connection), ("@U", w.Maker), ("@K", kind), ("@L", linkRevision) };

    /// <summary>Removes every job of the connections.</summary>
    private static Task CleanAsync(params Guid[] connections) =>
        ExecAsync($"DELETE FROM {Jobs} WHERE ConnectionId IN (SELECT value FROM (VALUES (@A), (@B), (@C)) v(value) WHERE value IS NOT NULL);",
            ("@A", connections.ElementAtOrDefault(0)), ("@B", connections.ElementAtOrDefault(1)), ("@C", connections.ElementAtOrDefault(2)));

    /// <summary>Runs <paramref name="body"/> with a fresh user without login in the given roles, then drops it.</summary>
    private static async Task WithUserAsync(string[] roles, Func<string, Task> body)
    {
        var user = FixedTestData.UniqueName("t_ll");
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

    /// <summary>The kind is reference data and the filtered evidence index exists.</summary>
    [Fact]
    public async Task Kind_IsReferenceData_AndTheEvidenceIndexExists()
    {
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM ref.RelationalJobKindCodes WHERE JobKind = N'LinkLoginCheck';"));
        Assert.Equal(1, await ScalarAsync(
            "SELECT COUNT(*) FROM sys.indexes WHERE name = N'IX_RelationalIntrospectionJobs_LinkRevision' AND object_id = OBJECT_ID(N'connectors.RelationalIntrospectionJobs') AND has_filter = 1;"));
    }

    /// <summary>A LinkLoginCheck job needs a LinkRevisionId, and every other kind refuses one (CHECK 547); the valid job inserts.</summary>
    [Fact]
    public async Task LinkRevisionId_IsRequiredExactlyForALinkLoginCheck()
    {
        var a = await ArrangeAsync();
        try
        {
            Assert.Equal(547, (await FailsAsync(InsertSql, InsertArgs(a.W, a.Connection, Kind, null))).Number);
            foreach (var other in new[] { "Test", "Introspection", "QueryTest" })
            {
                Assert.Equal(547, (await FailsAsync(InsertSql, InsertArgs(a.W, a.Connection, other, a.Revision))).Number);
            }

            await InsertJobAsync(a.W, a.Connection, Kind, a.Revision);
        }
        finally
        {
            await CleanAsync(a.Connection);
        }
    }

    /// <summary>A link revision of a link of ANOTHER connection is refused by the trigger (50554).</summary>
    [Fact]
    public async Task Trigger_RefusesALinkOfAnotherConnection()
    {
        var a = await ArrangeAsync();
        var spare = await NewConnectionWithPairAsync(a.W, null, null);
        try
        {
            Assert.Equal(50554, (await FailsAsync(InsertSql, InsertArgs(a.W, spare, Kind, a.Revision))).Number);
        }
        finally
        {
            await CleanAsync(a.Connection, spare);
        }
    }

    /// <summary>A link revision with no credential pair is refused by the trigger (50555).</summary>
    [Fact]
    public async Task Trigger_RefusesALinkRevisionWithoutAPair()
    {
        var w = await NewWorldAsync();
        var c = await NewConnectionWithPairAsync(w, null, null);
        var link = await NewLinkAsync(w, c, w.ProjectA);
        var noPair = await NewPendingRevisionAsync(w, link);
        try
        {
            Assert.Equal(50555, (await FailsAsync(InsertSql, InsertArgs(w, c, Kind, noPair))).Number);
        }
        finally
        {
            await CleanAsync(c);
        }
    }

    /// <summary>The tenant-composite foreign key refuses a job of tenant B that names a link revision of tenant A (547 from FK_RelationalIntrospectionJobs_LinkRevision).</summary>
    [Fact]
    public async Task ForeignKey_RefusesALinkRevisionOfAnotherTenant()
    {
        await using var secondTenant = await HoldSecondTenantAsync();
        var a = await ArrangeAsync();
        var w2 = await NewWorldAsync(FixedTestData.TestSettings);
        var c2 = await NewConnectionWithPairAsync(w2, null, null);
        try
        {
            var error = await FailsAsync(InsertSql, InsertArgs(w2, c2, Kind, a.Revision));
            Assert.Equal(547, error.Number);
            Assert.Contains("FK_RelationalIntrospectionJobs_LinkRevision", error.Message);
        }
        finally
        {
            await CleanAsync(a.Connection, c2);
        }
    }

    /// <summary>LinkRevisionId cannot change: the trigger refuses it even for the owner (50473), and neither restricted role may update the column.</summary>
    [Fact]
    public async Task LinkRevisionId_IsImmutable_AndDeniedToBothRoles()
    {
        var a = await ArrangeAsync();
        var link2 = await NewLinkAsync(a.W, a.Connection, a.W.ProjectB);
        var asset = await NewCredentialAssetAsync(a.W.TenantId, null, "Relational", FixedTestData.UniqueName("scope"));
        var pair = await RowAsync(asset);
        var second = await NewPendingRevisionAsync(a.W, link2, 1, asset, pair.Item1, pair.Item2);
        var job = await InsertJobAsync(a.W, a.Connection, Kind, a.Revision);
        try
        {
            var p = new (string, object?)[] { ("@J", job), ("@L", second) };
            Assert.Equal(50473, (await FailsAsync($"UPDATE {Jobs} SET LinkRevisionId = @L WHERE JobId = @J;", p)).Number);
            await WithUserAsync(Runner, user => DeniedAsync(user, $"UPDATE {Jobs} SET LinkRevisionId = @L WHERE JobId = @J;", p));
            await WithUserAsync(PlatformApi, user => DeniedAsync(user, $"UPDATE {Jobs} SET LinkRevisionId = @L WHERE JobId = @J;", p));
        }
        finally
        {
            await CleanAsync(a.Connection);
        }
    }

    /// <summary>A completed LinkLoginCheck may carry WarningCodes (the write-right codes) but no proposal, counts or Truncated.</summary>
    [Fact]
    public async Task KindFields_AllowWarningCodes_RefuseProposalAndCounts()
    {
        var a = await ArrangeAsync();
        var job = await InsertJobAsync(a.W, a.Connection, Kind, a.Revision);
        try
        {
            await ExecAsync($"UPDATE {Jobs} SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'test' WHERE JobId = @J;", ("@J", job));
            const string complete = "Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK'";
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET {complete}, ProposalJson = N'{{}}' WHERE JobId = @J;", ("@J", job))).Number);
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET {complete}, ObjectCount = 1 WHERE JobId = @J;", ("@J", job))).Number);
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET {complete}, ColumnCount = 1 WHERE JobId = @J;", ("@J", job))).Number);
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET {complete}, Truncated = 1 WHERE JobId = @J;", ("@J", job))).Number);
            await ExecAsync($"UPDATE {Jobs} SET {complete}, WarningCodes = N'LOGIN_CAN_WRITE' WHERE JobId = @J;", ("@J", job));
        }
        finally
        {
            await CleanAsync(a.Connection);
        }
    }

    /// <summary>The hash is refused at insert (50553), is set once on a LinkLoginCheck job (then cannot change or clear), and Introspection/QueryTest rows still refuse it.</summary>
    [Fact]
    public async Task TestedTargetSha256_OnALinkLoginCheck_SetOnceNeverAtInsert()
    {
        var a = await ArrangeAsync();
        try
        {
            Assert.Equal(50553, (await FailsAsync(
                $"INSERT INTO {Jobs} (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind, LinkRevisionId, TestedTargetSha256) SELECT NEWID(), @T, @C, RevisionId, @U, @K, @L, '{Sha}' FROM connectors.ConnectionRevisions WHERE ConnectionId = @C;",
                InsertArgs(a.W, a.Connection, Kind, a.Revision))).Number);
            var job = await InsertJobAsync(a.W, a.Connection, Kind, a.Revision);
            await ExecAsync($"UPDATE {Jobs} SET TestedTargetSha256 = '{Sha}' WHERE JobId = @J;", ("@J", job));
            Assert.Equal(50553, (await FailsAsync($"UPDATE {Jobs} SET TestedTargetSha256 = '{new string('b', 64)}' WHERE JobId = @J;", ("@J", job))).Number);
            Assert.Equal(50553, (await FailsAsync($"UPDATE {Jobs} SET TestedTargetSha256 = NULL WHERE JobId = @J;", ("@J", job))).Number);
            await CleanAsync(a.Connection);

            var queryTest = await InsertJobAsync(a.W, a.Connection, "QueryTest", null);
            Assert.Equal(547, (await FailsAsync($"UPDATE {Jobs} SET TestedTargetSha256 = '{Sha}' WHERE JobId = @J;", ("@J", queryTest))).Number);
        }
        finally
        {
            await CleanAsync(a.Connection);
        }
    }

    /// <summary>The Runner may set the hash on its LinkLoginCheck job; the Platform API may not update it.</summary>
    [Fact]
    public async Task TestedTargetSha256_RunnerMaySet_PlatformApiMayNot()
    {
        var a = await ArrangeAsync();
        var job = await InsertJobAsync(a.W, a.Connection, Kind, a.Revision);
        try
        {
            await WithUserAsync(Runner, user => AsUserAsync(user, $"UPDATE {Jobs} SET TestedTargetSha256 = '{Sha}' WHERE JobId = @J;", ("@J", job)));
            await WithUserAsync(PlatformApi, user => DeniedAsync(user, $"UPDATE {Jobs} SET TestedTargetSha256 = '{Sha}' WHERE JobId = @J;", ("@J", job)));
        }
        finally
        {
            await CleanAsync(a.Connection);
        }
    }

    /// <summary>The existing one-open-job-per-connection index still applies: a second Pending LinkLoginCheck (or any kind) on the connection is refused (2601/2627).</summary>
    [Fact]
    public async Task OneOpenJobPerConnection_StillAppliesToALinkLoginCheck()
    {
        var a = await ArrangeAsync();
        try
        {
            await InsertJobAsync(a.W, a.Connection, Kind, a.Revision);
            var error = await FailsAsync(InsertSql, InsertArgs(a.W, a.Connection, "Test", null));
            Assert.True(error.Number is 2601 or 2627, $"expected a unique violation but got {error.Number}");
        }
        finally
        {
            await CleanAsync(a.Connection);
        }
    }
}
