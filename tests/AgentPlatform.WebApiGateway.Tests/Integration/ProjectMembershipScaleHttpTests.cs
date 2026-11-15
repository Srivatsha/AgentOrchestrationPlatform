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
    }

    /// <summary>Engine history double: no history.</summary>
    private sealed class EmptyTrace : IRunTraceSource
    {
        /// <inheritdoc />
        public Task<RunTrace> GetTraceAsync(RunId runId, CancellationToken cancellationToken = default) => Task.FromResult(new RunTrace(null, null));
    }

    /// <summary>Seeds the tenant personas, the 2,300 member projects (Author, Approver and Project Owner are members of all), and one run, task and session in a member and in the non-member project.</summary>
    public async Task InitializeAsync()
    {
        _t = await PersonaTenant.CreateAsync();
        _seed = await MassMembershipSeed.SeedProjectsAsync(TestSupport.ConnectionString, _t.TenantId, _t.Users["Admin"], new Dictionary<string, Guid>
        {
            ["Author"] = _t.Users["Author"],
            ["Approver"] = _t.Users["Approver"],
            ["Project Owner"] = _t.Users["Project Owner"],
        });

        (_runMember, _taskMember) = await NewWorkflowWithRunAndTaskAsync(_seed.MemberProjectIds[0]);
        (_runHidden, _taskHidden) = await NewWorkflowWithRunAndTaskAsync(_seed.NonMemberProjectId);
        _approvals.Pending.AddRange(new[] { _taskMember, _taskHidden });

        _sessionMember = Guid.NewGuid();
        _sessionHidden = Guid.NewGuid();
        await ExecAsync("INSERT INTO studio.ChatSessions (SessionId, TenantId, ProjectId, WorkflowId, OwnerUserId, Title) VALUES (@S, @T, @P, NULL, @U, 'member');",
            ("@S", _sessionMember), ("@T", _t.TenantId), ("@P", _seed.MemberProjectIds[0]), ("@U", _t.Users["Author"]));
        await ExecAsync("INSERT INTO studio.ChatSessions (SessionId, TenantId, ProjectId, WorkflowId, OwnerUserId, Title) VALUES (@S, @T, @P, NULL, @U, 'hidden');",
            ("@S", _sessionHidden), ("@T", _t.TenantId), ("@P", _seed.NonMemberProjectId), ("@U", _t.Users["Author"]));
    }

    /// <summary>Removes the member rows (the projects stay: workflows reference them; the tenant is throwaway).</summary>
    public async Task DisposeAsync() =>
        await ExecAsync("DELETE FROM projects.ProjectMembers WHERE TenantId = @T;", ("@T", _t.TenantId));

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

    /// <summary>The dashboard summary (EfPlatformMetricsService, five scoped queries) succeeds and counts only the member project's run.</summary>
    [Fact]
    public async Task Dashboard_Summary_Succeeds_AndCountsOnlyMemberProjects()
    {
        var reply = await GetAsync("Author", "/api/v1/dashboard/summary?windowDays=7");
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(1, reply.Json.GetProperty("runs").GetProperty("running").GetInt32());
    }

    /// <summary>The approvals inbox (EfApprovalTaskListReader) lists the member project's task and hides the non-member one.</summary>
    [Fact]
    public async Task Approvals_List_IncludesMemberTask_ExcludesNonMemberTask()
    {
        var reply = await GetAsync("Approver", "/api/v1/approvals");
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var ids = reply.Json.EnumerateArray().Select(t => t.GetProperty("taskId").GetGuid()).ToList();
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

    /// <summary>The usage report (SqlUsageQueryService) for a Project Owner of 2,300 projects succeeds; it used to refuse above 1,000.</summary>
    [Fact]
    public async Task Usage_ForOwnerOfMoreThan2100Projects_Succeeds()
    {
        var reply = await GetAsync("Project Owner", "/api/v1/usage");
        Assert.Equal(HttpStatusCode.OK, reply.Status);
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
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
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
