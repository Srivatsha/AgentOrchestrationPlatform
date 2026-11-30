// File: ProjectMembershipChatApprovalsHttpTests.cs
// build-admin-users, security-review follow-up: end-to-end proof through the real Gateway host, the real SQL
// database and the REAL SqlProjectAccessPolicy that the routes which reach billable or mutating collaborators
// are gated by project membership BEFORE the collaborator is called.
//   - Studio chat: a hidden WorkflowId, and a SessionId whose session sits in a hidden project, each give exactly
//     the 404 a missing workflow / missing session gives, and the LLM gateway double records zero calls.
//   - Approvals: resolving a task of a hidden project is the same 404 as a missing task and the Approvals client
//     double is never called; the inbox list and detail hide such a task from a non-member while an Admin sees it.
//   - Usage and project provider keys: a hidden project is the same 404 as a missing one.
// Only the LLM gateway, the Approvals client and the engine trace are doubles (outside this database).

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain.Enums;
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

/// <summary>Membership enforcement for chat, approvals, usage and provider keys; see this file's header.</summary>
public sealed class ProjectMembershipChatApprovalsHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private static readonly Regex GuidPattern = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);

    private readonly WebApplicationFactory<Program> _factory;
    private readonly CountingLlmGateway _llm = new();
    private readonly RecordingApprovals _approvals = new();
    private PersonaTenant _t = null!;
    private Guid _projectA;
    private Guid _projectB;
    private Guid _workflowA;
    private Guid _workflowB;
    private Guid _taskA;
    private Guid _taskB;
    private Guid _hiddenSession;

    /// <summary>Creates the class over the shared host with the LLM gateway, Approvals client and engine trace swapped for doubles.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public ProjectMembershipChatApprovalsHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ILlmGateway>();
            services.AddSingleton<ILlmGateway>(_llm);
            services.RemoveAll<IApprovalTaskService>();
            services.AddSingleton<IApprovalTaskService>(_approvals);
            services.RemoveAll<IRunTraceSource>();
            services.AddSingleton<IRunTraceSource>(new EmptyTrace());
        }));
    }

    /// <summary>Counts calls so a refused chat turn can be proven never to reach the billable LLM.</summary>
    private sealed class CountingLlmGateway : ILlmGateway
    {
        private int _calls;

        /// <summary>How many times the gateway was reached.</summary>
        public int Calls => Volatile.Read(ref _calls);

        /// <inheritdoc />
        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(new LlmResponse("test", "test-model", "assistant reply", 1, 1, TimeSpan.Zero, 0m, BudgetStatus.Ok));
        }
    }

    /// <summary>Approvals client double: scripts the visible list, counts resolves, and reports an unknown task as not found like the real service.</summary>
    private sealed class RecordingApprovals : IApprovalTaskService
    {
        private int _resolveCalls;

        /// <summary>Task ids the Approvals service would list as visible (pending).</summary>
        public List<Guid> Pending { get; } = new();

        /// <summary>How many times ResolveAsync was reached.</summary>
        public int ResolveCalls => Volatile.Read(ref _resolveCalls);

        /// <inheritdoc />
        public Task ResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment)
        {
            Interlocked.Increment(ref _resolveCalls);
            throw new ApprovalTaskNotFoundException(taskId.Value.ToString());
        }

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

    /// <summary>Seeds a throwaway tenant: project A (Author, Approver and a Project-Owner-persona holder are members), project B (nobody), a workflow and a pending task in each, and a chat session in B owned by the Author.</summary>
    public async Task InitializeAsync()
    {
        _t = await PersonaTenant.CreateAsync();
        _t.Users["PO2"] = await TestSupport.CreateUserWithPersonaAsync(_t.TenantId, "Project Owner");
        _projectA = await NewProjectAsync("A");
        _projectB = await NewProjectAsync("B");
        await AddMemberAsync(_projectA, _t.Users["Author"], "Author");
        await AddMemberAsync(_projectA, _t.Users["Approver"], "Approver");
        await AddMemberAsync(_projectA, _t.Users["PO2"], "Author");

        (_workflowA, _taskA) = await NewWorkflowWithTaskAsync(_projectA);
        (_workflowB, _taskB) = await NewWorkflowWithTaskAsync(_projectB);

        _hiddenSession = Guid.NewGuid();
        await ExecAsync("INSERT INTO studio.ChatSessions (SessionId, TenantId, ProjectId, WorkflowId, OwnerUserId, Title) VALUES (@S, @T, @P, NULL, @U, 'hidden');",
            ("@S", _hiddenSession), ("@T", _t.TenantId), ("@P", _projectB), ("@U", _t.Users["Author"]));
        _approvals.Pending.AddRange(new[] { _taskA, _taskB });
    }

    /// <summary>Nothing to clean up (throwaway tenant).</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    // ---------------------------------------------------------------- Studio chat

    /// <summary>A chat turn naming a hidden workflow is the same 404 as a missing workflow and never reaches the LLM; a member's own workflow does.</summary>
    [Fact]
    public async Task Chat_HiddenWorkflow_SameAs404ForMissing_NoLlmCall()
    {
        var hidden = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflow-studio/chat", ChatBody(workflowId: _workflowB, sessionId: null));
        var missing = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflow-studio/chat", ChatBody(workflowId: Guid.NewGuid(), sessionId: null));

        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        AssertSameProblem(missing, hidden);
        Assert.Equal(0, _llm.Calls);

        var member = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflow-studio/chat", ChatBody(workflowId: _workflowA, sessionId: null));
        Assert.Equal(HttpStatusCode.OK, member.Status);
        Assert.Equal(1, _llm.Calls);
    }

    /// <summary>A chat turn into a session of a hidden project (one the caller even owns) is the same 404 as a missing session and never reaches the LLM.</summary>
    [Fact]
    public async Task Chat_SessionInHiddenProject_SameAs404ForMissing_NoLlmCall()
    {
        var hidden = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflow-studio/chat", ChatBody(workflowId: null, sessionId: _hiddenSession));
        var missing = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflow-studio/chat", ChatBody(workflowId: null, sessionId: Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        AssertSameProblem(missing, hidden);
        Assert.Equal(0, _llm.Calls);
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM studio.ChatMessages WHERE SessionId = @S", ("@S", _hiddenSession)));
    }

    // ---------------------------------------------------------------- Approvals

    /// <summary>Resolving a hidden-project task is the same 404 as a missing task and the Approvals client is never called; a member's task reaches it.</summary>
    [Fact]
    public async Task ApprovalResolve_HiddenTask_SameAs404ForMissing_ApprovalsClientNeverCalled()
    {
        var body = new { decision = "approved", comment = "t" };
        var hidden = await SendAsync("Approver", HttpMethod.Post, $"/api/v1/approvals/{_taskB}/resolve", body, idempotent: true);
        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        Assert.Equal(0, _approvals.ResolveCalls);

        var missing = await SendAsync("Approver", HttpMethod.Post, $"/api/v1/approvals/{Guid.NewGuid()}/resolve", body, idempotent: true);
        Assert.Equal(HttpStatusCode.NotFound, missing.Status);
        AssertSameProblem(missing, hidden);
        Assert.Equal(1, _approvals.ResolveCalls);

        // A member's own task is not stopped by the Gateway check: the Approvals client is reached.
        await SendAsync("Approver", HttpMethod.Post, $"/api/v1/approvals/{_taskA}/resolve", body, idempotent: true);
        Assert.Equal(2, _approvals.ResolveCalls);
    }

    /// <summary>The inbox list hides a hidden-project task from a non-member (Approver of A) and an Admin without membership sees both.</summary>
    [Fact]
    public async Task ApprovalList_HiddenTaskAbsent_AdminSeesIt()
    {
        var memberReply = (await SendAsync("Approver", HttpMethod.Get, "/api/v1/approvals", null)).Json;
        var member = memberReply.GetProperty("items").EnumerateArray().Select(t => TaskId(t)).ToList();
        Assert.Equal(member.Count, memberReply.GetProperty("totalCount").GetInt32());
        Assert.Contains(_taskA, member);
        Assert.DoesNotContain(_taskB, member);

        var admin = (await SendAsync("Admin", HttpMethod.Get, "/api/v1/approvals", null)).Json.GetProperty("items").EnumerateArray().Select(t => TaskId(t)).ToList();
        Assert.Contains(_taskA, admin);
        Assert.Contains(_taskB, admin);
    }

    /// <summary>The inbox detail of a hidden-project task is the same 404 as a missing task for a non-member, and 200 for a member of its project and for an Admin.</summary>
    [Fact]
    public async Task ApprovalDetail_HiddenTask_SameAs404ForMissing_AdminAndMemberAllowed()
    {
        var hiddenToMember = await SendAsync("Approver", HttpMethod.Get, $"/api/v1/approvals/{_taskB}", null);
        var missing = await SendAsync("Approver", HttpMethod.Get, $"/api/v1/approvals/{Guid.NewGuid()}", null);
        Assert.Equal(HttpStatusCode.NotFound, hiddenToMember.Status);
        AssertSameProblem(missing, hiddenToMember);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync("Approver", HttpMethod.Get, $"/api/v1/approvals/{_taskA}", null)).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync("Admin", HttpMethod.Get, $"/api/v1/approvals/{_taskB}", null)).Status);
    }

    // ---------------------------------------------------------------- Usage and project provider keys

    /// <summary>Usage of a project the caller is not a member of is the same 404 as a missing project; an Admin may read it.</summary>
    [Fact]
    public async Task Usage_HiddenProject_SameAs404ForMissing_AdminAllowed()
    {
        var hidden = await SendAsync("PO2", HttpMethod.Get, $"/api/v1/usage?projectId={_projectB}", null);
        var missing = await SendAsync("PO2", HttpMethod.Get, $"/api/v1/usage?projectId={Guid.NewGuid()}", null);
        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        AssertSameProblem(missing, hidden);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync("Admin", HttpMethod.Get, $"/api/v1/usage?projectId={_projectB}", null)).Status);
    }

    /// <summary>A hidden project's provider keys are the same 404 as a missing project's; an Admin may list them.</summary>
    [Fact]
    public async Task ProjectProviderKeys_HiddenProject_SameAs404ForMissing_AdminAllowed()
    {
        var hidden = await SendAsync("PO2", HttpMethod.Get, $"/api/v1/projects/{_projectB}/llm/provider-keys", null);
        var missing = await SendAsync("PO2", HttpMethod.Get, $"/api/v1/projects/{Guid.NewGuid()}/llm/provider-keys", null);
        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        AssertSameProblem(missing, hidden);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync("Admin", HttpMethod.Get, $"/api/v1/projects/{_projectB}/llm/provider-keys", null)).Status);
    }

    // ---------------------------------------------------------------- member persona allow-list

    /// <summary>A membership grant may carry Project Owner, Author, Approver, Viewer or Operator but never Admin (nor an unknown id): 400 and no row; an allowed persona is 204.</summary>
    [Fact]
    public async Task MembershipWrite_PersonaAllowList_AdminAndUnknownRefused_AllowedPersonaAccepted()
    {
        var target = _t.Users["Viewer"];
        var adminRole = await PersonaTenant.ScalarGuidAsync("SELECT RoleId FROM tenancy.Roles WHERE Name = @N", ("@N", "Admin"));
        var viewerRole = await PersonaTenant.ScalarGuidAsync("SELECT RoleId FROM tenancy.Roles WHERE Name = @N", ("@N", "Viewer"));

        var asAdmin = await SendAsync("Admin", HttpMethod.Post, $"/api/v1/projects/{_projectA}/members", new { userId = target, personaRoleId = adminRole });
        var unknown = await SendAsync("Admin", HttpMethod.Post, $"/api/v1/projects/{_projectA}/members", new { userId = target, personaRoleId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, asAdmin.Status);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.Status);
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM projects.ProjectMembers WHERE ProjectId = @P AND UserId = @U", ("@P", _projectA), ("@U", target)));

        var allowed = await SendAsync("Admin", HttpMethod.Post, $"/api/v1/projects/{_projectA}/members", new { userId = target, personaRoleId = viewerRole });
        Assert.Equal(HttpStatusCode.NoContent, allowed.Status);

        // Operator is an allowed member persona (owner decision 2026-11-29).
        var operatorRole = await PersonaTenant.ScalarGuidAsync("SELECT RoleId FROM tenancy.Roles WHERE Name = @N", ("@N", "Operator"));
        var asOperator = await SendAsync("Admin", HttpMethod.Post, $"/api/v1/projects/{_projectA}/members", new { userId = target, personaRoleId = operatorRole });
        Assert.Equal(HttpStatusCode.NoContent, asOperator.Status);
    }

    // ---------------------------------------------------------------- helpers

    private sealed record Reply(HttpStatusCode Status, string Body, JsonElement Json);

    /// <summary>Builds a chat request body.</summary>
    /// <param name="workflowId">The workflow, or null.</param>
    /// <param name="sessionId">The session, or null.</param>
    private static object ChatBody(Guid? workflowId, Guid? sessionId) =>
        new { workflowGraphJson = "{}", messages = new[] { new { role = "user", content = "hello" } }, workflowId, sessionId };

    /// <summary>Reads a task id out of an inbox row (the wire name is camel-cased taskId).</summary>
    /// <param name="row">The JSON row.</param>
    private static Guid TaskId(JsonElement row) => row.GetProperty("taskId").GetGuid();

    /// <summary>Sends one request as a persona of the throwaway tenant.</summary>
    /// <param name="persona">The persona.</param>
    /// <param name="method">The method.</param>
    /// <param name="path">The path.</param>
    /// <param name="body">Optional JSON body.</param>
    /// <param name="idempotent">Adds an Idempotency-Key header (required by the approval resolve route).</param>
    private async Task<Reply> SendAsync(string persona, HttpMethod method, string path, object? body, bool idempotent = false)
    {
        using var client = await _t.ClientAsync(_factory, persona);
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (idempotent)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        JsonElement json = default;
        var trimmed = text.TrimStart();
        if (trimmed.Length > 0 && (trimmed[0] == '{' || trimmed[0] == '['))
        {
            json = JsonDocument.Parse(text).RootElement.Clone();
        }

        return new Reply(response.StatusCode, text, json);
    }

    /// <summary>Asserts a hidden-resource problem is identical to the missing-resource one (status, title with ids normalised, problem status).</summary>
    /// <param name="missing">The reference response.</param>
    /// <param name="hidden">The response under test.</param>
    private static void AssertSameProblem(Reply missing, Reply hidden)
    {
        Assert.Equal(missing.Status, hidden.Status);
        Assert.Equal(Normalise(missing), Normalise(hidden));

        static string Normalise(Reply r)
        {
            var title = GuidPattern.Replace(r.Json.GetProperty("title").GetString() ?? string.Empty, "{id}");
            return $"{(int)r.Status}|{title}|{r.Json.GetProperty("status").GetInt32()}";
        }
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

    /// <summary>Inserts a project of the throwaway tenant.</summary>
    /// <param name="label">A name prefix.</param>
    private async Task<Guid> NewProjectAsync(string label)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", _t.TenantId), ("@N", $"{label}-{id:N}"), ("@U", _t.Users["Admin"]));
        return id;
    }

    /// <summary>Adds a project member carrying the named persona.</summary>
    /// <param name="projectId">The project.</param>
    /// <param name="userId">The user.</param>
    /// <param name="roleName">The persona name.</param>
    private async Task AddMemberAsync(Guid projectId, Guid userId, string roleName) =>
        await ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;",
            ("@P", projectId), ("@U", userId), ("@T", _t.TenantId), ("@R", roleName));

    /// <summary>Inserts a workflow in a project with a run and a Pending approval task assigned to the Approver role.</summary>
    /// <param name="projectId">The workflow's project.</param>
    /// <returns>The workflow id and the task id.</returns>
    private async Task<(Guid WorkflowId, Guid TaskId)> NewWorkflowWithTaskAsync(Guid projectId)
    {
        Guid w = Guid.NewGuid(), v = Guid.NewGuid(), r = Guid.NewGuid(), task = Guid.NewGuid();
        await ExecAsync(
            @"INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
              VALUES (@W, @T, @N, 'membership test', @U, SYSUTCDATETIME(), @P);
              INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
              VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());
              INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
              VALUES (@R, @T, @V, NULL, 'Running', @Rs, SYSUTCDATETIME(), NULL);
              INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, CreatedAt)
              VALUES (@K, @R, 'gate', 'Pending', 'role:Approver', DATEADD(hour, 1, SYSUTCDATETIME()), SYSUTCDATETIME());",
            ("@W", w), ("@T", _t.TenantId), ("@N", $"chatappr-{w:N}"), ("@U", _t.Users["Admin"]), ("@P", projectId), ("@V", v), ("@R", r), ("@Rs", r.ToString()), ("@K", task));
        return (w, task);
    }
}
