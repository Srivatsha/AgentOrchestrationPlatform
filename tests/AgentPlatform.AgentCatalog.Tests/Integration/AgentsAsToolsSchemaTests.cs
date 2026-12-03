// File: AgentsAsToolsSchemaTests.cs
// Proves the 0086 migration (build-agents-as-tools, queue step 17.1b-1) holds in SQL Server itself, by writing with raw SQL that bypasses every service: the seeded Kind and call-state
// reference rows, the frozen Kind of a published agent version, the delegate pins (no self-pin, published callee only, same tenant, frozen with a published version), the
// execution.RunAgentCalls guard (terminal rows are final, depth and tenant rules, end time exactly when terminal, refusal codes are codes) and the depth-limit tenant setting constraint.

using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Direct-SQL tests of the objects added by migration 0086; see the file header.</summary>
public sealed class AgentsAsToolsSchemaTests
{
    /// <summary>Inserts an agent in a tenant and one version of it (Draft, or Published through the UPDATE the trigger vets). Rows are tracked and removed by id where SQL allows.</summary>
    /// <param name="tenantId">The agent's tenant.</param>
    /// <param name="published">True to publish the version.</param>
    /// <returns>The agent id and the version id.</returns>
    private static async Task<(Guid AgentId, Guid VersionId)> NewVersionAsync(Guid tenantId, bool published)
    {
        var agentId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var user = FixedUser(0);
        await ExecAsync("INSERT INTO agents.Agents (AgentId, TenantId, Name, OwnerUserId) VALUES (@A, @T, @N, @U);", ("@A", agentId), ("@T", tenantId), ("@N", FixedTestData.UniqueName("tool-agent")), ("@U", user));
        TrackAgent(agentId);
        await ExecAsync(
            "INSERT INTO agents.AgentVersions (AgentVersionId, AgentId, VersionNumber, Status, SystemInstructions, MaxIterations, MaxContextTokens, AuthoredBy) VALUES (@V, @A, 1, 'Draft', 'x', 5, 1000, @U);",
            ("@V", versionId), ("@A", agentId), ("@U", user));
        if (published)
        {
            await ExecAsync("UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;", ("@U", FixedUser(1)), ("@V", versionId));
        }

        return (agentId, versionId);
    }

    /// <summary>Runs a statement that must be refused by SQL Server and returns the error.</summary>
    /// <param name="sql">The parameterized statement.</param>
    /// <param name="parameters">Name and value pairs.</param>
    /// <returns>The SqlException.</returns>
    private static async Task<SqlException> FailsAsync(string sql, params (string Name, object? Value)[] parameters) =>
        await Assert.ThrowsAsync<SqlException>(() => ExecAsync(sql, parameters));

    /// <summary>Reads one value back.</summary>
    /// <param name="sql">A single-value SELECT.</param>
    /// <returns>The first column of the first row.</returns>
    private static async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }

    /// <summary>Kind and call-state reference rows are seeded as the brief says: Reasoning is the only available kind; working, completed, failed and refused are the states in use.</summary>
    [Fact]
    public async Task ReferenceRows_AreSeeded()
    {
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM ref.AgentKinds WHERE KindCode = 'Reasoning' AND IsAvailable = 1"));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM ref.AgentKinds WHERE IsAvailable = 1"));
        Assert.Equal(2, await ScalarAsync("SELECT COUNT(*) FROM ref.AgentKinds WHERE KindCode IN ('Deterministic', 'External') AND IsAvailable = 0"));
        Assert.Equal(7, await ScalarAsync("SELECT COUNT(*) FROM ref.AgentCallStates"));
        Assert.Equal(4, await ScalarAsync("SELECT COUNT(*) FROM ref.AgentCallStates WHERE IsAvailable = 1 AND StateCode IN ('working', 'completed', 'failed', 'refused')"));
        Assert.Equal(4, await ScalarAsync("SELECT COUNT(*) FROM ref.AgentCallStates WHERE IsTerminal = 1 AND StateCode IN ('completed', 'failed', 'canceled', 'refused')"));
    }

    /// <summary>A version defaults to Reasoning, must name a ref kind, may change while Draft and is frozen once Published (also while publishing).</summary>
    [Fact]
    public async Task Kind_DefaultsToReasoning_AndIsFrozenWhenPublished()
    {
        var tenant = await MainTenantAsync();
        var (_, draft) = await NewVersionAsync(tenant, false);
        Assert.Equal("Reasoning", await ScalarAsync($"SELECT Kind FROM agents.AgentVersions WHERE AgentVersionId = '{draft}'"));
        await FailsAsync("UPDATE agents.AgentVersions SET Kind = 'Nonsense' WHERE AgentVersionId = @V;", ("@V", draft));

        await ExecAsync("UPDATE agents.AgentVersions SET Kind = 'External' WHERE AgentVersionId = @V;", ("@V", draft));
        var publishChanged = await FailsAsync(
            "UPDATE agents.AgentVersions SET Kind = 'Reasoning', Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;", ("@V", draft), ("@U", FixedUser(1)));
        Assert.Equal(50322, publishChanged.Number);

        await ExecAsync("UPDATE agents.AgentVersions SET Kind = 'Reasoning' WHERE AgentVersionId = @V;", ("@V", draft));
        await ExecAsync("UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;", ("@V", draft), ("@U", FixedUser(1)));
        Assert.Equal(50321, (await FailsAsync("UPDATE agents.AgentVersions SET Kind = 'External' WHERE AgentVersionId = @V;", ("@V", draft))).Number);
    }

    /// <summary>A draft pins a published callee; a self-pin, a draft callee and a callee of another tenant are refused; a published caller's pins are frozen.</summary>
    [Fact]
    public async Task Delegates_FollowTheToolPinRules()
    {
        var main = await MainTenantAsync();
        var (_, caller) = await NewVersionAsync(main, false);
        var (_, callee) = await NewVersionAsync(main, true);
        var (_, callee2) = await NewVersionAsync(main, true);
        var (_, draftCallee) = await NewVersionAsync(main, false);
        var (_, foreignDraft) = await NewVersionAsync(await OtherTenantAsync(), false);

        const string insert = "INSERT INTO agents.AgentVersionDelegates (AgentVersionId, DelegateAgentVersionId) VALUES (@A, @D);";
        Assert.Equal(547, (await FailsAsync(insert, ("@A", caller), ("@D", caller))).Number);
        Assert.Equal(50564, (await FailsAsync(insert, ("@A", caller), ("@D", draftCallee))).Number);
        Assert.Equal(50562, (await FailsAsync(insert, ("@A", foreignDraft), ("@D", callee))).Number);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersionDelegates WHERE AgentVersionId IN ('" + caller + "', '" + foreignDraft + "')"));

        await ExecAsync(insert, ("@A", caller), ("@D", callee));
        Assert.Equal(2627, (await FailsAsync(insert, ("@A", caller), ("@D", callee))).Number); // primary key: one pin per pair

        await ExecAsync("UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;", ("@U", FixedUser(1)), ("@V", caller));
        Assert.Equal(50561, (await FailsAsync("DELETE FROM agents.AgentVersionDelegates WHERE AgentVersionId = @A;", ("@A", caller))).Number);
        Assert.Equal(50561, (await FailsAsync(insert, ("@A", caller), ("@D", callee2))).Number);
    }

    /// <summary>The depth-limit setting is bounded 1 to 3 by a CHECK constraint with default 3, so no writer can raise it above the hard maximum.</summary>
    [Fact]
    public async Task MaxDelegationDepth_IsBoundedInSql()
    {
        Assert.Equal(1, await ScalarAsync(
            "SELECT COUNT(*) FROM sys.check_constraints WHERE name = 'CK_TenantAgentSettings_MaxDelegationDepth' AND definition LIKE '%>=(1)%' AND definition LIKE '%<=(3)%'"));
        Assert.Equal(1, await ScalarAsync(
            "SELECT COUNT(*) FROM sys.default_constraints WHERE name = 'DF_TenantAgentSettings_MaxDelegationDepth' AND definition = '((3))'"));
    }

    /// <summary>The call record: a root row starts working and ends once; a terminal row never changes; depth, tenant, end-time and refusal-code rules hold; deleting the run removes the rows.</summary>
    [Fact]
    public async Task RunAgentCalls_Guard()
    {
        var w = await ProjectLinkTestSupport.NewWorldAsync();
        var (_, versionId) = await ProjectLinkTestSupport.NewWorkflowAsync(w, null, null);
        var (agentId, agentVersion) = await NewVersionAsync(w.TenantId, false);
        var runId = Guid.NewGuid();
        await ExecAsync("INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, Status, DtfInstanceId, StartedAt) VALUES (@R, @T, @V, 'Running', @D, SYSUTCDATETIME());",
            ("@R", runId), ("@T", w.TenantId), ("@V", versionId), ("@D", "agtools-test-" + runId.ToString("N")));
        try
        {
            var root = Guid.NewGuid();
            var child = Guid.NewGuid();
            const string insert = @"INSERT INTO execution.RunAgentCalls (RunId, NodeId, CallId, ParentCallId, TenantId, AgentId, AgentVersionId, Kind, Depth, State, RefusalCode, StartedAt, EndedAt)
                VALUES (@R, 'n1', @C, @P, @T, @A, @V, 'Reasoning', @D, @S, @RC, SYSUTCDATETIME(), @E);";
            (string, object?)[] Args(Guid call, Guid? parent, int depth, string state, string? refusal = null, object? ended = null, Guid? tenant = null) =>
                new (string, object?)[] { ("@R", runId), ("@C", call), ("@P", parent), ("@T", tenant ?? w.TenantId), ("@A", agentId), ("@V", agentVersion), ("@D", depth), ("@S", state), ("@RC", refusal), ("@E", ended) };

            await ExecAsync(insert, Args(root, null, 0, "working"));
            await ExecAsync(insert, Args(child, root, 1, "working"));

            Assert.Equal(547, (await FailsAsync(insert, Args(Guid.NewGuid(), null, 1, "working"))).Number);          // a root is depth 0
            Assert.Equal(547, (await FailsAsync(insert, Args(Guid.NewGuid(), root, 4, "working"))).Number);          // depth above the hard maximum
            Assert.Equal(50567, (await FailsAsync(insert, Args(Guid.NewGuid(), root, 2, "working"))).Number);        // not exactly one level below the parent
            Assert.Equal(547, (await FailsAsync(insert, Args(Guid.NewGuid(), Guid.NewGuid(), 1, "working"))).Number); // unknown parent
            Assert.Equal(50565, (await FailsAsync(insert, Args(Guid.NewGuid(), root, 1, "completed"))).Number);      // terminal without an end time
            Assert.Equal(50565, (await FailsAsync(insert, Args(Guid.NewGuid(), root, 1, "working", null, DateTime.UtcNow.AddMinutes(1)))).Number);
            Assert.Equal(50566, (await FailsAsync(insert, Args(Guid.NewGuid(), root, 1, "working", tenant: await OtherTenantAsync()))).Number);
            Assert.Equal(547, (await FailsAsync(insert, Args(Guid.NewGuid(), root, 1, "bogus"))).Number);            // state is a ref row
            Assert.Equal(547, (await FailsAsync(insert, Args(Guid.NewGuid(), root, 1, "refused", "free text here", DateTime.UtcNow.AddMinutes(1)))).Number);

            await ExecAsync(insert, Args(Guid.NewGuid(), root, 1, "refused", "DELEGATION_CYCLE", DateTime.UtcNow.AddMinutes(1)));

            const string finish = "UPDATE execution.RunAgentCalls SET State = 'completed', InputTokens = 10, OutputTokens = 5, Cost = 0.0123, EndedAt = SYSUTCDATETIME() WHERE RunId = @R AND CallId = @C AND State = 'working';";
            await ExecAsync("UPDATE execution.RunAgentCalls SET InputTokens = 3 WHERE RunId = @R AND CallId = @C;", ("@R", runId), ("@C", child)); // a working row may update in place
            await ExecAsync(finish, ("@R", runId), ("@C", child));
            Assert.Equal(50563, (await FailsAsync("UPDATE execution.RunAgentCalls SET State = 'failed', EndedAt = SYSUTCDATETIME() WHERE RunId = @R AND CallId = @C;", ("@R", runId), ("@C", child))).Number);
            Assert.Equal(50563, (await FailsAsync("UPDATE execution.RunAgentCalls SET Cost = 9 WHERE RunId = @R AND CallId = @C;", ("@R", runId), ("@C", child))).Number);
            Assert.Equal(50563, (await FailsAsync("UPDATE execution.RunAgentCalls SET StartedAt = DATEADD(day, -1, StartedAt) WHERE RunId = @R AND CallId = @C;", ("@R", runId), ("@C", root))).Number); // identity column
            Assert.Equal(3, await ScalarAsync($"SELECT COUNT(*) FROM execution.RunAgentCalls WHERE RunId = '{runId}'"));
        }
        finally
        {
            await ExecAsync("DELETE FROM execution.RunHistory WHERE RunId = @R;", ("@R", runId));
        }

        Assert.Equal(0, await ScalarAsync($"SELECT COUNT(*) FROM execution.RunAgentCalls WHERE RunId = '{runId}'"));
    }
}
