// File: RunOperationsRealImplementationTests.cs
// Real-implementation tests (architect rule 6a) for two run-operations classes the unit tests only cover
// with fakes:
//   - WorkflowRunCanceller, composed by the production container over the REAL EF repository, the REAL
//     run reader and the REAL Durable Task dispatcher (a real task hub in the Gateway tests' private schema)
//   - EfApprovalTaskListReader over the real hitl / execution / registry / tenancy tables
// Everything is seeded through plain SQL into throwaway tenants, like the sibling integration tests.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Real-store tests of <c>WorkflowRunCanceller</c> and <c>EfApprovalTaskListReader</c>.</summary>
public sealed class RunOperationsRealImplementationTests : IAsyncLifetime
{
    private ServiceProvider _root = null!;
    private Guid _tenantId;
    private Guid _userId;
    private readonly List<Guid> _seededRuns = new();

    /// <summary>Builds the production container and uses the fixed Test Main tenant and Admin user.</summary>
    public async Task InitializeAsync()
    {
        _root = TestSupport.BuildServiceProvider();
        (_tenantId, _userId) = await TestSupport.CreateTestTenantAsync();
    }

    /// <summary>Marks every run this test seeded as Cancelled (so none stays active against a shared tenant's run quota), then disposes the container.</summary>
    /// <remarks>Steps: 1. Set each seeded run that is still non-terminal to Cancelled (rows stay; nothing is deleted). 2. Dispose the container.</remarks>
    public async Task DisposeAsync()
    {
        foreach (var runId in _seededRuns)
        {
            await ExecAsync(
                "UPDATE execution.RunHistory SET Status = 'Cancelled', CompletedAt = SYSUTCDATETIME() WHERE RunId = @R AND Status NOT IN ('Completed', 'Failed', 'Cancelled');",
                ("@R", runId));
        }

        await _root.DisposeAsync();
    }

    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> ScalarAsync<T>(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return (T)(await command.ExecuteScalarAsync())!;
    }

    private async Task<(Guid WorkflowId, Guid VersionId)> SeedWorkflowAsync(Guid tenantId, string name, string graphJson = "{}")
    {
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt)
            VALUES (@W, @T, @N, 'real impl test', @U, SYSUTCDATETIME());
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 4, @G, HASHBYTES('SHA2_256', @G), 'Draft', @U, SYSUTCDATETIME());",
            ("@W", workflowId), ("@T", tenantId), ("@N", $"{name} {workflowId:N}"), ("@U", _userId), ("@V", versionId), ("@G", graphJson));
        return (workflowId, versionId);
    }

    private async Task<Guid> SeedRunAsync(Guid tenantId, Guid versionId, string status, string? input = null)
    {
        var runId = Guid.NewGuid();
        _seededRuns.Add(runId);
        await ExecAsync(@"
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@R, @T, @V, NULL, @S, @R_s, SYSUTCDATETIME(), NULL);
            IF @I IS NOT NULL INSERT INTO execution.RunInputs (RunId, InputPayloadJson) VALUES (@R, @I);",
            ("@R", runId), ("@R_s", runId.ToString()), ("@T", tenantId), ("@V", versionId), ("@S", status), ("@I", input));
        return runId;
    }

    private static Task<string> RunStatusAsync(Guid runId) =>
        ScalarAsync<string>("SELECT Status FROM execution.RunHistory WHERE RunId = @R;", ("@R", runId));

    private static Task<int> CancelRequestCountAsync(Guid runId) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM execution.RunCancellationRequests WHERE RunId = @R;", ("@R", runId));

    private static Task<int> CancelEventCountAsync(Guid runId) =>
        ScalarAsync<int>($"SELECT COUNT(*) FROM {TestSupport.DtfSchemaName}.NewEvents WHERE InstanceID = @Id AND Name = 'RunCancelRequested';", ("@Id", runId.ToString()));

    private Task WithCancellerAsync(Func<IWorkflowRunCanceller, IWorkflowRunDispatcher, Task> body) =>
        TestSupport.RunAsTenantAsync(_root, _tenantId, sp =>
            body(sp.GetRequiredService<IWorkflowRunCanceller>(), sp.GetRequiredService<IWorkflowRunDispatcher>()));

    // ------------------------------------------------------------------ WorkflowRunCanceller

    /// <summary>A Queued run with no orchestration instance is cancelled directly in the database; no event is raised, the request is recorded.</summary>
    [Fact]
    public async Task Canceller_QueuedRunWithNoInstance_IsCancelledDirectly()
    {
        var (_, versionId) = await SeedWorkflowAsync(_tenantId, "Queued cancel");
        var runId = await SeedRunAsync(_tenantId, versionId, "Queued");

        await WithCancellerAsync((canceller, _) =>
            canceller.RequestCancelAsync(new RunId(runId), new TenantId(_tenantId), new UserId(_userId), "no longer needed", CancellationToken.None));

        Assert.Equal("Cancelled", await RunStatusAsync(runId));
        Assert.Equal(1, await CancelRequestCountAsync(runId));
        Assert.Equal(0, await CancelEventCountAsync(runId));
    }

    /// <summary>A Running run with a real orchestration instance keeps its status (the Runner ends it) and a real cancel event lands on the task hub.</summary>
    [Fact]
    public async Task Canceller_RunningRunWithAnInstance_RaisesTheCancelEvent_AndLeavesTheStatus()
    {
        var (_, versionId) = await SeedWorkflowAsync(_tenantId, "Running cancel");
        var runId = await SeedRunAsync(_tenantId, versionId, "Running");

        await WithCancellerAsync(async (canceller, dispatcher) =>
        {
            await dispatcher.DispatchAsync(new RunId(runId), new WorkflowVersionId(versionId), "{}");
            await canceller.RequestCancelAsync(new RunId(runId), new TenantId(_tenantId), new UserId(_userId), null, CancellationToken.None);
        });

        // The run is not ended by the Gateway. (The real reader reconciles a not-yet-claimed instance to Dispatched.)
        Assert.Contains(await RunStatusAsync(runId), new[] { "Running", "Dispatched" });
        Assert.Equal(1, await CancelRequestCountAsync(runId));
        Assert.Equal(1, await CancelEventCountAsync(runId));
    }

    /// <summary>A Running run with NO instance yet records the request and raises nothing; the starter's post-dispatch check delivers it later.</summary>
    [Fact]
    public async Task Canceller_RunningRunWithNoInstanceYet_RecordsTheRequestOnly()
    {
        var (_, versionId) = await SeedWorkflowAsync(_tenantId, "No instance");
        var runId = await SeedRunAsync(_tenantId, versionId, "Running");

        await WithCancellerAsync((canceller, _) =>
            canceller.RequestCancelAsync(new RunId(runId), new TenantId(_tenantId), new UserId(_userId), null, CancellationToken.None));

        Assert.Equal("Running", await RunStatusAsync(runId));
        Assert.Equal(1, await CancelRequestCountAsync(runId));
        Assert.Equal(0, await CancelEventCountAsync(runId));
    }

    /// <summary>A second cancel is idempotent: still one recorded request.</summary>
    [Fact]
    public async Task Canceller_RepeatedRequest_RecordsOnce()
    {
        var (_, versionId) = await SeedWorkflowAsync(_tenantId, "Repeat cancel");
        var runId = await SeedRunAsync(_tenantId, versionId, "Running");

        await WithCancellerAsync(async (canceller, _) =>
        {
            await canceller.RequestCancelAsync(new RunId(runId), new TenantId(_tenantId), new UserId(_userId), "first", CancellationToken.None);
            await canceller.RequestCancelAsync(new RunId(runId), new TenantId(_tenantId), new UserId(_userId), "second", CancellationToken.None);
        });

        Assert.Equal(1, await CancelRequestCountAsync(runId));
    }

    /// <summary>A run that already ended is refused, and nothing is recorded.</summary>
    [Fact]
    public async Task Canceller_TerminalRun_IsRefused()
    {
        var (_, versionId) = await SeedWorkflowAsync(_tenantId, "Terminal cancel");
        var runId = await SeedRunAsync(_tenantId, versionId, "Completed");

        await Assert.ThrowsAsync<RunAlreadyTerminalException>(() => WithCancellerAsync((canceller, _) =>
            canceller.RequestCancelAsync(new RunId(runId), new TenantId(_tenantId), new UserId(_userId), null, CancellationToken.None)));

        Assert.Equal(0, await CancelRequestCountAsync(runId));
    }

    /// <summary>Another tenant's run is not found, and nothing is recorded.</summary>
    [Fact]
    public async Task Canceller_OtherTenantsRun_IsNotFound()
    {
        var (otherTenant, otherUser) = await TestSupport.CreateOtherTenantAsync();
        var (_, versionId) = await SeedWorkflowAsync(otherTenant, "Other tenant cancel");
        var runId = await SeedRunAsync(otherTenant, versionId, "Running");

        await Assert.ThrowsAsync<RunNotFoundException>(() => WithCancellerAsync((canceller, _) =>
            canceller.RequestCancelAsync(new RunId(runId), new TenantId(_tenantId), new UserId(otherUser), null, CancellationToken.None)));

        Assert.Equal(0, await CancelRequestCountAsync(runId));
        Assert.Equal("Running", await RunStatusAsync(runId));
    }

    // ------------------------------------------------------------------ EfApprovalTaskListReader

    private static Task SeedTaskAsync(Guid taskId, Guid runId, string nodeId, string status, string rule, Guid? resolvedBy = null, string? decision = null, string? comment = null) =>
        ExecAsync(@"
            INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, ResolvedBy, Decision, Comment, ResolvedAt, CreatedAt)
            VALUES (@Id, @R, @N, @S, @Rule, DATEADD(HOUR, 1, SYSUTCDATETIME()), @By, @D, @C, CASE WHEN @By IS NULL THEN NULL ELSE SYSUTCDATETIME() END, SYSUTCDATETIME());",
            ("@Id", taskId), ("@R", runId), ("@N", nodeId), ("@S", status), ("@Rule", rule), ("@By", resolvedBy), ("@D", decision), ("@C", comment));

    /// <summary>The reader enriches only the requested ids of the caller's tenant: names, version, node display name, resolver, and a real assignee (role name or user display name).</summary>
    [Fact]
    public async Task ListReader_EnrichesRequestedTasks_WithRealAssignees_AndNames()
    {
        const string graph = "{\"StartNodeId\":\"gate\",\"Nodes\":[{\"NodeId\":\"gate\",\"NodeType\":\"approval.human\",\"DisplayName\":\"Spend sign-off\"}]}";
        var (workflowId, versionId) = await SeedWorkflowAsync(_tenantId, "Listed", graph);
        var runId = await SeedRunAsync(_tenantId, versionId, "Running");
        var roleTask = Guid.NewGuid();
        var userTask = Guid.NewGuid();
        var resolvedTask = Guid.NewGuid();
        await SeedTaskAsync(roleTask, runId, "gate", "Pending", "role:Approver");
        await SeedTaskAsync(userTask, runId, "gate", "Pending", $"user:{_userId}");
        await SeedTaskAsync(resolvedTask, runId, "other-node", "Resolved", "role:Approver", _userId, "Approved", "ok");

        var reader = new EfApprovalTaskListReader(TestSupport.ConnectionString);
        var views = await reader.GetAsync(new TenantId(_tenantId), new[] { roleTask, userTask, resolvedTask });

        Assert.Equal(new[] { roleTask, userTask, resolvedTask }, views.Select(v => v.TaskId));
        var role = views[0];
        Assert.Equal("role", role.AssigneeKind);
        Assert.Equal("Approver", role.Assignee);
        Assert.Equal("Spend sign-off", role.NodeName);
        Assert.Equal(workflowId, role.WorkflowId);
        Assert.Equal(4, role.WorkflowVersionNumber);
        Assert.StartsWith("Listed ", role.WorkflowName);
        Assert.Equal(runId, role.RunId);
        Assert.Equal("user", views[1].AssigneeKind);
        Assert.Equal("Test Main Admin", views[1].Assignee);
        var resolved = views[2];
        Assert.Equal("other-node", resolved.NodeName);
        Assert.Equal("Resolved", resolved.Status);
        Assert.Equal(_userId, resolved.ResolvedBy);
        Assert.Equal("Test Main Admin", resolved.ResolvedByName);
        Assert.Equal("Approved", resolved.Decision);
        Assert.Equal("ok", resolved.Comment);
    }

    /// <summary>Another tenant's task id is dropped, as if it did not exist; unknown ids and an empty list return nothing.</summary>
    [Fact]
    public async Task ListReader_IsTenantScoped_AndIgnoresUnknownIds()
    {
        var (otherTenant, _) = await TestSupport.CreateOtherTenantAsync();
        var (_, otherVersion) = await SeedWorkflowAsync(otherTenant, "Other tenant listed");
        var otherRun = await SeedRunAsync(otherTenant, otherVersion, "Running");
        var otherTask = Guid.NewGuid();
        await SeedTaskAsync(otherTask, otherRun, "gate", "Pending", "role:Approver");

        var (_, versionId) = await SeedWorkflowAsync(_tenantId, "Own listed");
        var ownRun = await SeedRunAsync(_tenantId, versionId, "Running");
        var ownTask = Guid.NewGuid();
        await SeedTaskAsync(ownTask, ownRun, "gate", "Pending", "role:Approver");

        var reader = new EfApprovalTaskListReader(TestSupport.ConnectionString);
        var views = await reader.GetAsync(new TenantId(_tenantId), new[] { otherTask, Guid.NewGuid(), ownTask });
        var none = await reader.GetAsync(new TenantId(_tenantId), Array.Empty<Guid>());

        Assert.Equal(new[] { ownTask }, views.Select(v => v.TaskId));
        Assert.Empty(none);
    }

    /// <summary>The stored run input is returned for the owning tenant only.</summary>
    [Fact]
    public async Task ListReader_GetRunInput_IsTenantScoped()
    {
        var (_, versionId) = await SeedWorkflowAsync(_tenantId, "Input read");
        var runId = await SeedRunAsync(_tenantId, versionId, "Running", input: "{\"k\":1}");
        var reader = new EfApprovalTaskListReader(TestSupport.ConnectionString);

        Assert.Equal("{\"k\":1}", await reader.GetRunInputAsync(runId, new TenantId(_tenantId)));
        Assert.Null(await reader.GetRunInputAsync(runId, new TenantId(Guid.NewGuid())));
    }
}
