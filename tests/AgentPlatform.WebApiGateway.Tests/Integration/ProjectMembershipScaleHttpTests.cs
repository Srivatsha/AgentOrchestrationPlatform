// File: ProjectMembershipScaleHttpTests.cs
// build-membership-hardening, "no parameter ceiling": end-to-end proof through the real Gateway host and the real SQL
// database that a user who is a member of MORE than 2,100 projects (SQL Server's per-command parameter limit is about
// 2,100) can still use every membership-filtered Gateway list. Before the fix these lists bound one SQL parameter per
// accessible project and returned a 500 for such a user; the usage report even refused above 1,000 projects.
// One throwaway tenant: an Author, an Approver and a Project Owner are each a member of 2,300 projects (set-based seed,
// see MassMembershipSeed); a 2,301st project has no members. A workflow with a run, a pending approval task and a chat
// session exists in a member project and in the non-member project. Each test asserts a 200, the member project's data
// present and the non-member project's data absent. The Approvals client and engine trace are doubles, as in the
// sibling membership tests; everything else is real.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Membership-filtered Gateway lists for a user in more than 2,100 projects; see this file's header.</summary>
public sealed class ProjectMembershipScaleHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private static readonly Regex GuidPattern = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);

    private readonly WebApplicationFactory<Program> _factory;
    private readonly ScriptedApprovals _approvals = new();
    private PersonaTenant _t = null!;
    private MassMembershipSeed _seed = null!;
    private FixedTestData.LockScope _lock = null!;
    private Guid _runMember;
    private Guid _runHidden;
    private Guid _taskMember;
    private Guid _taskHidden;
    private Guid _sessionMember;
    private Guid _sessionHidden;

    /// <summary>Creates the class over the shared host with the Approvals client and engine trace swapped for doubles.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public ProjectMembershipScaleHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IApprovalTaskService>();
            services.AddSingleton<IApprovalTaskService>(_approvals);
            services.RemoveAll<IRunTraceSource>();
            services.AddSingleton<IRunTraceSource>(new EmptyTrace());
        }));
    }

    /// <summary>Approvals client double that lists the scripted pending tasks as visible.</summary>
    private sealed class ScriptedApprovals : IApprovalTaskService
    {
        /// <summary>Task ids the Approvals service would list as pending.</summary>
        public List<Guid> Pending { get; } = new();

        /// <inheritdoc />
        public Task ResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment) =>
            throw new ApprovalTaskNotFoundException(taskId.Value.ToString());

        /// <inheritdoc />
        public Task<IReadOnlyList<Guid>> ListVisibleTaskIdsAsync(ApprovalListState state, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Guid>>(state == ApprovalListState.Pending ? Pending.ToList() : Array.Empty<Guid>());

        /// <inheritdoc />
        public Task<ApprovalTaskIdPage> ListVisibleTaskIdsPageAsync(ApprovalListState state, int page, int pageSize, CancellationToken cancellationToken = default, ApprovalListFilterSpec? filter = null)
        {
            var all = state == ApprovalListState.Pending ? Pending : new List<Guid>();
            return Task.FromResult(new ApprovalTaskIdPage(all.Skip((page - 1) * pageSize).Take(pageSize).ToList(), all.Count));
        }
    }

    /// <summary>Engine history double: no history.</summary>
    private sealed class EmptyTrace : IRunTraceSource
    {
        /// <inheritdoc />
        public Task<RunTrace> GetTraceAsync(RunId runId, CancellationToken cancellationToken = default) => Task.FromResult(new RunTrace(null, null));
    }

    /// <summary>Seeds the tenant personas, the 2,300 member projects (Author, Approver and Project Owner are members of all), and one run, task and session in a member and in the non-member project.</summary>
    /// <remarks>
    /// Steps: 1. Lock the fixed Test Settings tenant (the 2,300 projects make every list a whole-tenant count, and the tenant is cleaned in full at the end).
    /// 2. Use its fixed Admin, Author and Approver; the fixed Viewer is given the Project Owner persona for this test (the lock resets it). 3. Seed as before.
    /// </remarks>
    public async Task InitializeAsync()
    {
        _lock = await FixedTestData.LockAsync(FixedTestData.TestSettings);
        _t = await PersonaTenant.CreateSettingsAsync();
        await TestSupport.GrantPersonaAsync(FixedTestData.TestSettings, FixedTestData.Users.SettingsViewer, "Project Owner");
        _t.Users["Project Owner"] = FixedTestData.Users.SettingsViewer;
        _seed = await MassMembershipSeed.SeedProjectsAsync(TestSupport.ConnectionString, _t.TenantId, _t.Users["Admin"], new Dictionary<string, Guid>
        {
            ["Author"] = _t.Users["Author"],
            ["Approver"] = _t.Users["Approver"],
            ["Project Owner"] = _t.Users["Project Owner"],
        });

        (_runMember, _taskMember) = await NewWorkflowWithRunAndTaskAsync(_seed.MemberProjectIds[0]);
        (_runHidden, _taskHidden) = await NewWorkflowWithRunAndTaskAsync(_seed.NonMemberProjectId);
        _approvals.Pending.AddRange(new[] { _taskMember, _taskHidden });

        // The member project holds a small, distinct amount of every metric the dashboard queries cover; the hidden project holds
        // strictly more of each, so any leak of the hidden project shows up as a different number.
        await SeedMetricsAsync(_seed.MemberProjectIds[0], _runMember, completedRuns: 1, failedRuns: 0, queueNew: 1, queueFailed: 0, sessions: 1, cost: 2.5m, promptTokens: 100, resolvedMinutes: 2, breachedPending: 0);
        await SeedMetricsAsync(_seed.NonMemberProjectId, _runHidden, completedRuns: 3, failedRuns: 2, queueNew: 2, queueFailed: 1, sessions: 2, cost: 100m, promptTokens: 1000, resolvedMinutes: 60, breachedPending: 1);

        _sessionMember = Guid.NewGuid();
        _sessionHidden = Guid.NewGuid();
        await ExecAsync("INSERT INTO studio.ChatSessions (SessionId, TenantId, ProjectId, WorkflowId, OwnerUserId, Title) VALUES (@S, @T, @P, NULL, @U, 'member');",
            ("@S", _sessionMember), ("@T", _t.TenantId), ("@P", _seed.MemberProjectIds[0]), ("@U", _t.Users["Author"]));
        await ExecAsync("INSERT INTO studio.ChatSessions (SessionId, TenantId, ProjectId, WorkflowId, OwnerUserId, Title) VALUES (@S, @T, @P, NULL, @U, 'hidden');",
            ("@S", _sessionHidden), ("@T", _t.TenantId), ("@P", _seed.NonMemberProjectId), ("@U", _t.Users["Author"]));
    }

    /// <summary>Removes everything the class seeded for the tenant (dependents first), so the 2,300 projects do not accumulate in the shared test database and slow every later run; the tenant and its users stay, like every other persona test.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Delete the cost ledger, recorded sessions, approval rows, queues, chat sessions and runs of the tenant.
    /// 2. Delete the workflow versions and definitions, then the member rows and the projects (except those a published tool or agent of another test is scoped to: an immutable version keeps them) in batches of 500 (a single statement over thousands of rows escalates to a table lock that stalls the other test classes running in parallel).
    /// </remarks>
    public async Task DisposeAsync()
    {
        try
        {
            await CleanTenantAsync();
        }
        finally
        {
            await _lock.DisposeAsync();
        }
    }

    /// <summary>Deletes every row the class seeded in the Settings tenant (dependents first); see <see cref="DisposeAsync"/>.</summary>
    /// <returns>A task that completes when the rows are gone.</returns>
    private async Task CleanTenantAsync() =>
        await ExecAsync(
            @"DELETE FROM observability.CostLedger WHERE TenantId = @T;
              DELETE FROM security.SessionRecordingIndex WHERE RunId IN (SELECT RunId FROM execution.RunHistory WHERE TenantId = @T);
              DELETE FROM hitl.SlaEscalations WHERE ApprovalTaskId IN (SELECT ApprovalTaskId FROM hitl.ApprovalTasks WHERE RunId IN (SELECT RunId FROM execution.RunHistory WHERE TenantId = @T));
              DELETE FROM hitl.NotificationLog WHERE ApprovalTaskId IN (SELECT ApprovalTaskId FROM hitl.ApprovalTasks WHERE RunId IN (SELECT RunId FROM execution.RunHistory WHERE TenantId = @T));
              DELETE FROM hitl.ApprovalTasks WHERE RunId IN (SELECT RunId FROM execution.RunHistory WHERE TenantId = @T);
              DELETE FROM queues.QueueItems WHERE QueueId IN (SELECT QueueId FROM queues.WorkQueues WHERE TenantId = @T);
              DELETE FROM queues.WorkQueues WHERE TenantId = @T;
              DELETE FROM studio.ChatSessions WHERE TenantId = @T;
              DELETE FROM execution.RunHistory WHERE TenantId = @T;
              DELETE FROM registry.WorkflowVersions WHERE WorkflowId IN (SELECT WorkflowId FROM registry.WorkflowDefinitions WHERE TenantId = @T);
              DELETE FROM registry.WorkflowDefinitions WHERE TenantId = @T;
              DECLARE @Pinned TABLE (ProjectId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY);
              INSERT @Pinned SELECT DISTINCT ProjectId FROM agents.Tools WHERE TenantId = @T AND ProjectId IS NOT NULL;
              INSERT @Pinned SELECT DISTINCT a.ProjectId FROM agents.Agents a WHERE a.TenantId = @T AND a.ProjectId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM @Pinned x WHERE x.ProjectId = a.ProjectId);
              WHILE 1 = 1 BEGIN DELETE TOP (500) FROM projects.ProjectMembers WHERE TenantId = @T AND ProjectId NOT IN (SELECT ProjectId FROM @Pinned); IF @@ROWCOUNT = 0 BREAK; END;
              WHILE 1 = 1 BEGIN DELETE TOP (500) FROM projects.Projects WHERE TenantId = @T AND ProjectId NOT IN (SELECT ProjectId FROM @Pinned); IF @@ROWCOUNT = 0 BREAK; END;",
            ("@T", _t.TenantId));

    /// <summary>The project list (EfProjectReader) returns all 2,300 member projects and not the non-member one.</summary>
    [Fact]
    public async Task Projects_List_ReturnsAllMemberProjects_AndNotTheNonMemberOne()
    {
        var reply = await GetAsync("Author", "/api/v1/projects");
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var ids = reply.Json.EnumerateArray().Select(p => p.GetProperty("projectId").GetGuid()).ToHashSet();
        Assert.Equal(MassMembershipSeed.MemberProjectCount, ids.Count);
        Assert.True(ids.SetEquals(_seed.MemberProjectIds));
        Assert.DoesNotContain(_seed.NonMemberProjectId, ids);
    }

    /// <summary>The run list (SqlRunListStore) includes the member project's run and excludes the non-member one.</summary>
    [Fact]
    public async Task Runs_List_IncludesMemberRun_ExcludesNonMemberRun()
    {
        var reply = await GetAsync("Author", "/api/v1/runs?pageSize=200");
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var items = reply.Json.TryGetProperty("items", out var i) ? i : reply.Json;
        var ids = items.EnumerateArray().Select(r => Guid.Parse(GuidPattern.Match(r.GetProperty("runId").GetString()!).Value)).ToList();
        Assert.Contains(_runMember, ids);
        Assert.DoesNotContain(_runHidden, ids);
    }

    /// <summary>The dashboard summary (EfPlatformMetricsService, every ScopePredicate query) succeeds and every metric counts only the member project, never the hidden project's larger numbers.</summary>
    [Fact]
    public async Task Dashboard_Summary_Succeeds_AndCountsOnlyMemberProjects()
    {
        var reply = await GetAsync("Author", "/api/v1/dashboard/summary?windowDays=7");
        Assert.Equal(HttpStatusCode.OK, reply.Status);

        var runs = reply.Json.GetProperty("runs");
        Assert.Equal(1, runs.GetProperty("running").GetInt32());
        Assert.Equal(1, runs.GetProperty("completed").GetInt32());
        Assert.Equal(0, runs.GetProperty("failed").GetInt32());
        Assert.Equal(0, runs.GetProperty("queued").GetInt32());

        var approvals = reply.Json.GetProperty("approvals");
        Assert.Equal(1, approvals.GetProperty("pendingCount").GetInt32());
        Assert.Equal(0, approvals.GetProperty("breachedCount").GetInt32());
        Assert.Equal(2.0, approvals.GetProperty("medianResolutionMinutes").GetDouble(), 0.5);

        var queues = reply.Json.GetProperty("queues");
        Assert.Equal(1, queues.GetProperty("newCount").GetInt32());
        Assert.Equal(0, queues.GetProperty("failedCount").GetInt32());

        var cost = reply.Json.GetProperty("cost");
        Assert.Equal(2.5m, cost.GetProperty("totalCostUsd").GetDecimal());
        Assert.Equal(100, cost.GetProperty("totalPromptTokens").GetInt64());
        Assert.Equal(1, cost.GetProperty("callCount").GetInt32());

        var activity = reply.Json.GetProperty("agentActivity");
        Assert.Equal(1, activity.GetProperty("activeSessionCount").GetInt32());
        Assert.Equal(1, activity.GetProperty("totalSessionCountInWindow").GetInt32());
    }

    /// <summary>The approvals inbox (EfApprovalTaskListReader) lists the member project's task and hides the non-member one.</summary>
    [Fact]
    public async Task Approvals_List_IncludesMemberTask_ExcludesNonMemberTask()
    {
        var reply = await GetAsync("Approver", "/api/v1/approvals");
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var ids = reply.Json.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("taskId").GetGuid()).ToList();
        Assert.Contains(_taskMember, ids);
        Assert.DoesNotContain(_taskHidden, ids);
    }

    /// <summary>The chat session list (EfChatSessionStore) lists the member project's session and hides the non-member one.</summary>
    [Fact]
    public async Task ChatSessions_List_IncludesMemberSession_ExcludesNonMemberSession()
    {
        var reply = await GetAsync("Author", "/api/v1/workflow-studio/sessions");
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var ids = reply.Json.EnumerateArray().Select(s => s.GetProperty("sessionId").GetGuid()).ToList();
        Assert.Contains(_sessionMember, ids);
        Assert.DoesNotContain(_sessionHidden, ids);
    }

    /// <summary>The usage report (SqlUsageQueryService) for a Project Owner of 2,300 projects succeeds (it used to refuse above 1,000) and shows only the member project's spend, not the hidden project's.</summary>
    [Fact]
    public async Task Usage_ForOwnerOfMoreThan2100Projects_Succeeds()
    {
        var reply = await GetAsync("Project Owner", "/api/v1/usage");
        Assert.Equal(HttpStatusCode.OK, reply.Status);

        var projectIds = reply.Json.GetProperty("rows").EnumerateArray()
            .Where(r => r.GetProperty("projectId").ValueKind == JsonValueKind.String)
            .Select(r => r.GetProperty("projectId").GetGuid()).ToList();
        Assert.Contains(_seed.MemberProjectIds[0], projectIds);
        Assert.DoesNotContain(_seed.NonMemberProjectId, projectIds);

        var totals = reply.Json.GetProperty("totals");
        Assert.Equal(2.5m, totals.GetProperty("costUsd").GetDecimal());
        Assert.Equal(1, totals.GetProperty("callCount").GetInt32());
    }

    /// <summary>The access checks themselves (policy, owned projects) cope with the member count.</summary>
    [Fact]
    public async Task SingleProjectAccess_ForMemberAndNonMember_StillDecidedCorrectly()
    {
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("Author", $"/api/v1/runs/{_runMember}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync("Author", $"/api/v1/runs/{_runHidden}")).Status);
    }

    /// <summary>The reply of one request.</summary>
    private sealed record Reply(HttpStatusCode Status, string Body, JsonElement Json);

    /// <summary>GETs a path as a persona of the throwaway tenant.</summary>
    /// <param name="persona">The persona.</param>
    /// <param name="path">The path.</param>
    private async Task<Reply> GetAsync(string persona, string path)
    {
        using var client = await _t.ClientAsync(_factory, persona);
        using var response = await client.GetAsync(path);
        var text = await response.Content.ReadAsStringAsync();
        JsonElement json = default;
        var trimmed = text.TrimStart();
        if (trimmed.Length > 0 && (trimmed[0] == '{' || trimmed[0] == '['))
        {
            json = JsonDocument.Parse(text).RootElement.Clone();
        }

        return new Reply(response.StatusCode, text, json);
    }

    /// <summary>Executes one parameterized statement against the test database.</summary>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Named parameters.</param>
    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 180; // the seed and cleanup touch thousands of rows while other test classes run in parallel.
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Seeds the extra dashboard metrics for one project: finished runs, a resolved task, optional breached pending tasks, queue items, recorded sessions and cost ledger rows.</summary>
    /// <param name="projectId">The project that owns the data.</param>
    /// <param name="baseRunId">The project's existing run (its workflow version is reused for the extra runs).</param>
    /// <param name="completedRuns">Extra Completed runs finished now.</param>
    /// <param name="failedRuns">Extra Failed runs finished now.</param>
    /// <param name="queueNew">Queue items in status New.</param>
    /// <param name="queueFailed">Queue items in status Failed, ended now.</param>
    /// <param name="sessions">Active recorded sessions on the base run.</param>
    /// <param name="cost">Cost of the project's single ledger row.</param>
    /// <param name="promptTokens">Prompt tokens of that ledger row.</param>
    /// <param name="resolvedMinutes">Minutes between creation and resolution of the project's one resolved task.</param>
    /// <param name="breachedPending">Pending tasks whose SLA deadline has passed.</param>
    /// <remarks>
    /// Steps:
    /// 1. Insert the extra finished runs reusing the base run's workflow version.
    /// 2. Insert the resolved task (median input) and the breached pending tasks on the base run.
    /// 3. Insert a work queue in the project with its items, the recorded sessions and one cost ledger row.
    /// </remarks>
    private async Task SeedMetricsAsync(Guid projectId, Guid baseRunId, int completedRuns, int failedRuns, int queueNew, int queueFailed, int sessions, decimal cost, int promptTokens, int resolvedMinutes, int breachedPending)
    {
        foreach (var status in Enumerable.Repeat("Completed", completedRuns).Concat(Enumerable.Repeat("Failed", failedRuns)))
        {
            var run = Guid.NewGuid();
            await ExecAsync(
                @"INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
                  SELECT @R, @T, WorkflowVersionId, NULL, @S, @Rs, SYSUTCDATETIME(), SYSUTCDATETIME() FROM execution.RunHistory WHERE RunId = @B;",
                ("@R", run), ("@T", _t.TenantId), ("@S", status), ("@Rs", run.ToString()), ("@B", baseRunId));
        }

        await ExecAsync(
            @"INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, ResolvedBy, Decision, ResolvedAt, CreatedAt)
              VALUES (@K, @B, 'resolved-gate', 'Resolved', 'role:Approver', DATEADD(hour, 1, SYSUTCDATETIME()), @U, 'Approved', SYSUTCDATETIME(), DATEADD(minute, -@M, SYSUTCDATETIME()));",
            ("@K", Guid.NewGuid()), ("@B", baseRunId), ("@U", _t.Users["Admin"]), ("@M", resolvedMinutes));
        for (var i = 0; i < breachedPending; i++)
        {
            await ExecAsync(
                @"INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, CreatedAt)
                  VALUES (@K, @B, @N, 'Pending', 'role:Approver', DATEADD(hour, -1, SYSUTCDATETIME()), DATEADD(hour, -2, SYSUTCDATETIME()));",
                ("@K", Guid.NewGuid()), ("@B", baseRunId), ("@N", $"breached-{i}"));
        }

        var queue = Guid.NewGuid();
        await ExecAsync("INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, @P, @N);",
            ("@Q", queue), ("@T", _t.TenantId), ("@P", projectId), ("@N", $"scale-queue-{queue:N}"));
        for (var i = 0; i < queueNew + queueFailed; i++)
        {
            var failed = i >= queueNew;
            await ExecAsync(
                @"INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, SpecificContent, StartedAt, EndedAt)
                  VALUES (NEWID(), @Q, @S, '{}', @St, @En);",
                ("@Q", queue), ("@S", (byte)(failed ? 4 : 1)),
                ("@St", failed ? DateTime.UtcNow.AddSeconds(-5) : null), ("@En", failed ? DateTime.UtcNow : null));
        }

        for (var i = 0; i < sessions; i++)
        {
            await ExecAsync(
                @"INSERT INTO security.SessionRecordingIndex (SessionRecordingId, RunId, NodeId, TargetType, StoragePath, StartedAt, EndedAt)
                  VALUES (NEWID(), @B, @N, 'browser', 'scale/test', SYSUTCDATETIME(), NULL);",
                ("@B", baseRunId), ("@N", $"session-{i}"));
        }

        await ExecAsync(
            @"INSERT INTO observability.CostLedger (CostLedgerId, RunId, TenantId, Provider, Model, PromptTokens, CompletionTokens, CostUsd, RecordedAt, ProjectId)
              VALUES (NEWID(), NULL, @T, 'test', 'scale-model', @Pt, 10, @C, SYSUTCDATETIME(), @P);",
            ("@T", _t.TenantId), ("@Pt", promptTokens), ("@C", cost), ("@P", projectId));
    }

    /// <summary>Inserts a workflow in a project with one Running run and a Pending approval task assigned to the Approver role.</summary>
    /// <param name="projectId">The workflow's project.</param>
    /// <returns>The run id and the task id.</returns>
    private async Task<(Guid RunId, Guid TaskId)> NewWorkflowWithRunAndTaskAsync(Guid projectId)
    {
        Guid w = Guid.NewGuid(), v = Guid.NewGuid(), r = Guid.NewGuid(), task = Guid.NewGuid();
        await ExecAsync(
            @"INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
              VALUES (@W, @T, @N, 'membership scale test', @U, SYSUTCDATETIME(), @P);
              INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
              VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());
              INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
              VALUES (@R, @T, @V, NULL, 'Running', @Rs, SYSUTCDATETIME(), NULL);
              INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, CreatedAt)
              VALUES (@K, @R, 'gate', 'Pending', 'role:Approver', DATEADD(hour, 1, SYSUTCDATETIME()), SYSUTCDATETIME());",
            ("@W", w), ("@T", _t.TenantId), ("@N", $"scale-{w:N}"), ("@U", _t.Users["Admin"]), ("@P", projectId), ("@V", v), ("@R", r), ("@Rs", r.ToString()), ("@K", task));
        return (r, task);
    }
}
