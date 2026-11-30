// File: ProjectMembershipEnforcementHttpTests.cs
// build-admin-users: end-to-end proof, through the real Gateway host and the real SQL database (so the REAL
// SqlProjectAccessPolicy, SqlProjectScopeReader and the list queries, never a fake), that project access follows
// per-user membership. One throwaway tenant, two projects: project A has members (an Author, a Viewer, a Project
// Owner as owner, a second Project Owner-persona holder as a plain member), project B has none. For each route
// family: a member is allowed, a non-member gets the same 404 a missing resource gets, a tenant Admin
// without membership is allowed, lists exclude non-member projects, and a resource with no project is unchanged.
// Queue step 16: every test holds the fixed Test Settings tenant through HeldTenants (InitializeAsync and DisposeAsync): the subject is project membership (the second Project Owner is a fixed Settings
// user granted that persona), and the lists are read for the test's own projects, queues and runs because the held tenant keeps projects that published rows of other tests pin.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Membership enforcement across the Gateway route families; see this file's header.</summary>
public sealed class ProjectMembershipEnforcementHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private static readonly Regex GuidPattern = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);

    private readonly WebApplicationFactory<Program> _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _t = null!;
    private Guid _projectA;
    private Guid _projectB;
    private Guid _queueA;
    private Guid _queueB;
    private Guid _queueNone;
    private Guid _workflowA;
    private Guid _workflowB;
    private Guid _workflowNone;
    private Guid _runA;
    private Guid _runB;
    private Guid _runNone;

    /// <summary>Creates the class with the shared host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public ProjectMembershipEnforcementHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Seeds the tenant, projects, members and one queue, workflow and run per project (A, B, none).</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync();
        _t = _held.Tenant;
        _t.Users["PO2"] = await _held.SpareUserAsync("Project Owner");
        _projectA = await NewProjectAsync("A");
        _projectB = await NewProjectAsync("B");
        await AddMemberAsync(_projectA, _t.Users["Author"], "Author");
        await AddMemberAsync(_projectA, _t.Users["Viewer"], "Viewer");
        await AddMemberAsync(_projectA, _t.Users["Project Owner"], "Project Owner");
        await AddMemberAsync(_projectA, _t.Users["PO2"], "Author");

        _queueA = await NewQueueAsync("qa", _projectA);
        _queueB = await NewQueueAsync("qb", _projectB);
        _queueNone = await NewQueueAsync("qn", null);
        (_workflowA, _runA) = await NewWorkflowWithRunAsync(_projectA);
        (_workflowB, _runB) = await NewWorkflowWithRunAsync(_projectB);
        (_workflowNone, _runNone) = await NewWorkflowWithRunAsync(null);
    }

    /// <summary>Releases the held tenant (queues, workflows and runs are purged, projects and memberships are reset).</summary>
    /// <returns>A task that completes when the lock is released.</returns>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    // ---------------------------------------------------------------- projects list, metrics, dashboard

    /// <summary>The project list is filtered in the query: a member sees only their project, an Admin without membership sees both, a member of nothing sees none.</summary>
    [Fact]
    public async Task Projects_List_FiltersToMembership_AdminSeesAll()
    {
        // The held tenant keeps projects that published rows of other tests pin, so each list is read for this test's own two projects.
        var own = new[] { _projectA, _projectB };
        Assert.Equal(new[] { _projectA }, (await ProjectIdsAsync("Author")).Where(own.Contains).ToList());
        Assert.Equal(own.OrderBy(x => x), (await ProjectIdsAsync("Admin")).Where(own.Contains).OrderBy(x => x));
        Assert.Empty((await ProjectIdsAsync("Approver")).Where(own.Contains));
    }

    /// <summary>Project metrics and the dashboard: member 200, non-member the same 404 an unknown project gets, Admin 200.</summary>
    [Theory]
    [InlineData("/api/v1/projects/{0}/metrics")]
    [InlineData("/api/v1/dashboard/summary?projectId={0}")]
    public async Task ProjectScopedReads_MemberAllowed_NonMemberSameAs404_AdminAllowed(string template)
    {
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("Author", string.Format(template, _projectA))).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("Admin", string.Format(template, _projectB))).Status);
        var hidden = await GetAsync("Author", string.Format(template, _projectB));
        var missing = await GetAsync("Author", string.Format(template, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        AssertSameProblem(missing, hidden);
    }

    // ---------------------------------------------------------------- runs

    /// <summary>The run list is filtered in the query (member: A plus no-project; Admin: all; project filter on a hidden project: empty).</summary>
    [Fact]
    public async Task Runs_List_ExcludesNonMemberProjects_KeepsNullProject_AdminSeesAll()
    {
        var member = await RunIdsAsync("Viewer", string.Empty);
        Assert.Contains(_runA, member);
        Assert.Contains(_runNone, member);
        Assert.DoesNotContain(_runB, member);

        var admin = await RunIdsAsync("Admin", string.Empty);
        Assert.True(new[] { _runA, _runB, _runNone }.All(admin.Contains));

        Assert.Empty(await RunIdsAsync("Viewer", $"?projectId={_projectB}"));
    }

    /// <summary>Run detail, timeline and step details: member allowed, non-member the same 404 as a missing run, no-project run readable, Admin allowed.</summary>
    [Theory]
    [InlineData("/api/v1/runs/{0}")]
    [InlineData("/api/v1/runs/{0}/timeline")]
    [InlineData("/api/v1/runs/{0}/steps/node-1")]
    public async Task RunReads_MemberAllowed_NonMemberSameAs404_NullProjectUnchanged(string template)
    {
        var member = await GetAsync("Viewer", string.Format(template, _runA));
        var none = await GetAsync("Viewer", string.Format(template, _runNone));
        var admin = await GetAsync("Admin", string.Format(template, _runB));
        var hidden = await GetAsync("Viewer", string.Format(template, _runB));
        var missing = await GetAsync("Viewer", string.Format(template, Guid.NewGuid()));

        // A step that does not exist is a 404 even for an allowed caller, so only the run-level routes assert 200.
        if (!template.Contains("/steps/", StringComparison.Ordinal))
        {
            Assert.Equal(HttpStatusCode.OK, member.Status);
            Assert.Equal(HttpStatusCode.OK, none.Status);
            Assert.Equal(HttpStatusCode.OK, admin.Status);
        }

        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        AssertSameProblem(missing, hidden);
    }

    /// <summary>Cancelling and re-running a run in a hidden project is the same 404 as a missing run (the write path is gated, not only reads).</summary>
    [Theory]
    [InlineData("cancel")]
    [InlineData("rerun")]
    public async Task RunWrites_NonMember_SameAs404(string action)
    {
        var hidden = await SendAsync("Author", HttpMethod.Post, $"/api/v1/runs/{_runB}/{action}", new { });
        var missing = await SendAsync("Author", HttpMethod.Post, $"/api/v1/runs/{Guid.NewGuid()}/{action}", new { });
        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        AssertSameProblem(missing, hidden);
    }

    // ---------------------------------------------------------------- run start and the trigger path

    /// <summary>A person starting a run of a hidden workflow gets the same answer as for a workflow that does not exist; a member and an Admin are not refused by membership.</summary>
    [Fact]
    public async Task RunStart_PersonNonMember_SameAsMissingWorkflow_MemberAndAdminPass()
    {
        // Promote A and B to the served environment so that a refusal can only come from membership (an unpromoted workflow is also a 404).
        await ExecAsync("INSERT INTO registry.WorkflowPromotions (WorkflowId, Environment, PromotedVersionId) SELECT WorkflowId, 'Dev', WorkflowVersionId FROM registry.WorkflowVersions WHERE WorkflowId IN (@A, @B);", ("@A", _workflowA), ("@B", _workflowB));
        var hidden = await SendAsync("Author", HttpMethod.Post, "/api/v1/runs", new { workflowId = _workflowB.ToString(), inputPayloadJson = "{}" });
        var missing = await SendAsync("Author", HttpMethod.Post, "/api/v1/runs", new { workflowId = Guid.NewGuid().ToString(), inputPayloadJson = "{}" });
        Assert.True(hidden.Status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, "hidden workflow is refused");
        Assert.Equal(missing.Status, hidden.Status);

        var member = await SendAsync("Author", HttpMethod.Post, "/api/v1/runs", new { workflowId = _workflowA.ToString(), inputPayloadJson = "{}" });
        var admin = await SendAsync("Admin", HttpMethod.Post, "/api/v1/runs", new { workflowId = _workflowB.ToString(), inputPayloadJson = "{}" });
        Assert.NotEqual(hidden.Status, member.Status);
        Assert.NotEqual(hidden.Status, admin.Status);
    }

    /// <summary>A token whose subject is a trigger id is just a user with no persona now that the trigger caller fallback is gone (triggers start runs in process as the trigger-scheduler service account; see PlatformApi.Tests): it can start nothing, its own workflow included.</summary>
    [Fact]
    public async Task RunStart_ATriggerIdAsTokenSubject_HasNoStartAuthority_ForAnyWorkflow()
    {
        var triggerB = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.Triggers (TriggerId, WorkflowId, TriggerType, ConfigJson, IsEnabled) VALUES (@Trg, @W, 'Cron', '{}', 1);", ("@Trg", triggerB), ("@W", _workflowB));

        using var client = _factory.CreateClient();
        var tokenResponse = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new AgentPlatform.WebApiGateway.Api.Contracts.DevTokenHttpRequest(triggerB, _t.TenantId));
        tokenResponse.EnsureSuccessStatusCode();
        var token = (await tokenResponse.Content.ReadFromJsonAsync<AgentPlatform.WebApiGateway.Api.Contracts.DevTokenHttpResponse>())!.AccessToken;
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        async Task<HttpStatusCode> StartAsync(Guid workflowId)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/runs") { Content = JsonContent.Create(new { workflowId = workflowId.ToString(), inputPayloadJson = "{}" }) };
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.Forbidden, await StartAsync(_workflowB));
        Assert.Equal(HttpStatusCode.Forbidden, await StartAsync(_workflowA));
    }

    // ---------------------------------------------------------------- queues

    /// <summary>The queue list is filtered (member: A plus no-project; Admin: all) and queue items of a hidden queue are the same 404 as a missing queue.</summary>
    [Fact]
    public async Task Queues_ListFiltered_ItemsOfHiddenQueueSameAs404_AdminAllowed()
    {
        var ids = (await GetAsync("Author", "/api/v1/queues")).Json.EnumerateArray().Select(q => q.GetProperty("queueId").GetGuid()).ToList();
        Assert.Contains(_queueA, ids);
        Assert.Contains(_queueNone, ids);
        Assert.DoesNotContain(_queueB, ids);

        var admin = (await GetAsync("Admin", "/api/v1/queues")).Json.EnumerateArray().Select(q => q.GetProperty("queueId").GetGuid()).ToList();
        Assert.Contains(_queueB, admin);

        Assert.Equal(HttpStatusCode.OK, (await GetAsync("Author", $"/api/v1/queues/{_queueA}/items")).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("Author", $"/api/v1/queues/{_queueNone}/items")).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("Admin", $"/api/v1/queues/{_queueB}/items")).Status);
        var hidden = await GetAsync("Author", $"/api/v1/queues/{_queueB}/items");
        var missing = await GetAsync("Author", $"/api/v1/queues/{Guid.NewGuid()}/items");
        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        AssertSameProblem(missing, hidden);
    }

    /// <summary>Creating a queue into a hidden project is the same 404 as creating into a missing project; into a member project it succeeds; an Admin may create anywhere.</summary>
    [Fact]
    public async Task Queues_Create_IntoHiddenProject_SameAs404()
    {
        var hidden = await SendAsync("Author", HttpMethod.Post, "/api/v1/queues", new { name = "x" + Guid.NewGuid().ToString("N"), maxRetries = 1, projectId = _projectB });
        var missing = await SendAsync("Author", HttpMethod.Post, "/api/v1/queues", new { name = "x" + Guid.NewGuid().ToString("N"), maxRetries = 1, projectId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        AssertSameProblem(missing, hidden);

        Assert.Equal(HttpStatusCode.Created, (await SendAsync("Author", HttpMethod.Post, "/api/v1/queues", new { name = "y" + Guid.NewGuid().ToString("N"), maxRetries = 1, projectId = _projectA })).Status);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync("Admin", HttpMethod.Post, "/api/v1/queues", new { name = "z" + Guid.NewGuid().ToString("N"), maxRetries = 1, projectId = _projectB })).Status);
    }

    // ---------------------------------------------------------------- assets

    /// <summary>The asset list is filtered; writing an asset into a hidden project is the same 404 as a missing project; a member and an Admin can write.</summary>
    [Fact]
    public async Task Assets_ListFiltered_WriteIntoHiddenProject_SameAs404()
    {
        Assert.Equal(HttpStatusCode.NoContent, (await AssetAsync("Author", _projectA)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await AssetAsync("Author", null)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await AssetAsync("Admin", _projectB)).Status);

        var listed = (await GetAsync("Author", "/api/v1/assets")).Json.GetProperty("items").EnumerateArray()
            .Select(x => x.GetProperty("projectId").ValueKind == JsonValueKind.Null ? Guid.Empty : x.GetProperty("projectId").GetGuid()).ToList();
        Assert.Contains(_projectA, listed);
        Assert.Contains(Guid.Empty, listed);
        Assert.DoesNotContain(_projectB, listed);

        var hidden = await AssetAsync("Author", _projectB);
        var missing = await AssetAsync("Author", Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        AssertSameProblem(missing, hidden);
    }

    // ---------------------------------------------------------------- Studio: layouts, comments

    /// <summary>Comment routes: a hidden workflow reads exactly like one that does not exist; member, Admin and no-project workflows are unchanged. A hidden workflow's layout reads like a workflow with no saved layout.</summary>
    [Fact]
    public async Task StudioComments_AndLayouts_HiddenWorkflowSameAsMissing()
    {
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("Author", $"/api/v1/workflow-studio/workflows/{_workflowA}/comments")).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("Author", $"/api/v1/workflow-studio/workflows/{_workflowNone}/comments")).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("Admin", $"/api/v1/workflow-studio/workflows/{_workflowB}/comments")).Status);
        var hidden = await GetAsync("Author", $"/api/v1/workflow-studio/workflows/{_workflowB}/comments");
        var missing = await GetAsync("Author", $"/api/v1/workflow-studio/workflows/{Guid.NewGuid()}/comments");
        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        AssertSameProblem(missing, hidden);

        // No layout was ever saved for either workflow, so the member's own workflow and the hidden one answer identically.
        var hiddenLayout = await GetAsync("Author", $"/api/v1/workflow-studio/layouts/{_workflowB}");
        var plainLayout = await GetAsync("Author", $"/api/v1/workflow-studio/layouts/{_workflowA}");
        Assert.Equal(HttpStatusCode.NotFound, hiddenLayout.Status);
        AssertSameProblem(plainLayout, hiddenLayout);
    }

    // ---------------------------------------------------------------- project membership writes and lifecycle

    /// <summary>A Project Owner-persona holder who is only a plain member of a project cannot add members (403); the project's owner can (204); a Project Owner who is not a member sees the project as missing (404).</summary>
    [Fact]
    public async Task MembershipWrite_NonOwnerRefused_OwnerAllowed_NonMemberSees404()
    {
        var viewerRole = await RoleIdAsync("Viewer");
        var body = new { userId = _t.Users["Approver"], personaRoleId = viewerRole };

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync("PO2", HttpMethod.Post, $"/api/v1/projects/{_projectA}/members", body)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync("Project Owner", HttpMethod.Post, $"/api/v1/projects/{_projectA}/members", body)).Status);
        var hidden = await SendAsync("Project Owner", HttpMethod.Post, $"/api/v1/projects/{_projectB}/members", body);
        var missing = await SendAsync("Project Owner", HttpMethod.Post, $"/api/v1/projects/{Guid.NewGuid()}/members", body);
        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        AssertSameProblem(missing, hidden);

        // The new member now reaches the project; an Admin without membership can also administer it.
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("Approver", $"/api/v1/projects/{_projectA}/metrics")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync("Admin", HttpMethod.Delete, $"/api/v1/projects/{_projectA}/members/{_t.Users["Approver"]}", null)).Status);
    }

    /// <summary>The member list of a hidden project is the same 404 as a missing project.</summary>
    [Fact]
    public async Task MemberList_OfHiddenProject_SameAs404()
    {
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("Author", $"/api/v1/projects/{_projectA}/members")).Status);
        var hidden = await GetAsync("Author", $"/api/v1/projects/{_projectB}/members");
        var missing = await GetAsync("Author", $"/api/v1/projects/{Guid.NewGuid()}/members");
        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        AssertSameProblem(missing, hidden);
    }

    /// <summary>Archiving and restoring a project needs an Admin or its owner; a plain member with projects.manage is refused.</summary>
    [Fact]
    public async Task ProjectLifecycle_NeedsOwnerOrAdmin()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync("PO2", HttpMethod.Post, $"/api/v1/projects/{_projectA}/archive", null)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync("Project Owner", HttpMethod.Post, $"/api/v1/projects/{_projectA}/archive", null)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync("Admin", HttpMethod.Post, $"/api/v1/projects/{_projectA}/restore", null)).Status);
    }

    /// <summary>Whoever creates a project becomes its Project Owner member in the same transaction, and sees it in their list.</summary>
    [Fact]
    public async Task ProjectCreation_CreatorBecomesProjectOwnerMember()
    {
        var created = await SendAsync("Project Owner", HttpMethod.Post, "/api/v1/projects", new { name = "Created " + Guid.NewGuid().ToString("N"), description = "d" });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var projectId = created.Json.TryGetProperty("projectId", out var pid) ? pid.GetGuid() : Guid.Parse(created.Location!.Split('/').Last());
        var ownerRows = await PersonaTenant.ScalarAsync(
            "SELECT COUNT(*) FROM projects.ProjectMembers m JOIN tenancy.Roles r ON r.RoleId = m.RoleId WHERE m.ProjectId = @P AND m.UserId = @U AND r.Name = 'Project Owner'",
            ("@P", projectId), ("@U", _t.Users["Project Owner"]));
        Assert.Equal(1, ownerRows);
        Assert.Contains(projectId, await ProjectIdsAsync("Project Owner"));
        Assert.DoesNotContain(projectId, await ProjectIdsAsync("Author"));
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>One captured HTTP response.</summary>
    private sealed record Reply(HttpStatusCode Status, string Body, JsonElement Json, string? Location);

    /// <summary>Sends a request as a persona and captures status, body and location.</summary>
    private async Task<Reply> SendAsync(string persona, HttpMethod method, string path, object? body)
    {
        using var client = await _t.ClientAsync(_factory, persona);
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        JsonElement json = default;
        var trimmed = text.TrimStart();
        if (trimmed.Length > 0 && (trimmed[0] == '{' || trimmed[0] == '['))
        {
            json = JsonDocument.Parse(text).RootElement.Clone();
        }

        return new Reply(response.StatusCode, text, json, response.Headers.Location?.ToString());
    }

    /// <summary>GET as a persona.</summary>
    private Task<Reply> GetAsync(string persona, string path) => SendAsync(persona, HttpMethod.Get, path, null);

    /// <summary>The two problem responses must carry the same status and, with ids masked, the same title (the trace id differs per request and is ignored).</summary>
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

    /// <summary>The project ids a persona's project list returns.</summary>
    private async Task<List<Guid>> ProjectIdsAsync(string persona) =>
        (await GetAsync(persona, "/api/v1/projects")).Json.EnumerateArray().Select(p => p.GetProperty("projectId").GetGuid()).ToList();

    /// <summary>The run ids a persona's run list returns (first page).</summary>
    private async Task<List<Guid>> RunIdsAsync(string persona, string query)
    {
        var reply = await GetAsync(persona, "/api/v1/runs" + query + (query.Length == 0 ? "?pageSize=200" : "&pageSize=200"));
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var items = reply.Json.TryGetProperty("items", out var i) ? i : reply.Json;
        return items.EnumerateArray().Select(r => Guid.Parse(GuidPattern.Match(r.GetProperty("runId").GetString()!).Value)).ToList();
    }

    /// <summary>PUT a text asset with a unique name into a project.</summary>
    private Task<Reply> AssetAsync(string persona, Guid? projectId) =>
        SendAsync(persona, HttpMethod.Put, "/api/v1/assets", new { name = "a" + Guid.NewGuid().ToString("N"), projectId, assetTypeName = "Text", textValue = "v" });

    /// <summary>Looks a persona role id up by name.</summary>
    private static Task<Guid> RoleIdAsync(string name) =>
        PersonaTenant.ScalarGuidAsync("SELECT RoleId FROM tenancy.Roles WHERE Name = @N", ("@N", name));

    /// <summary>Executes a parameterized statement.</summary>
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

    /// <summary>Inserts an active project in the tenant.</summary>
    private async Task<Guid> NewProjectAsync(string label)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", _t.TenantId), ("@N", FixedTestData.UniqueName(label)), ("@U", _t.Users["Admin"]));
        return id;
    }

    /// <summary>Adds a member row with a persona role (by name).</summary>
    private async Task AddMemberAsync(Guid projectId, Guid userId, string roleName) =>
        await ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;",
            ("@P", projectId), ("@U", userId), ("@T", _t.TenantId), ("@R", roleName));

    /// <summary>Inserts a queue (project optional).</summary>
    private async Task<Guid> NewQueueAsync(string label, Guid? projectId)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name, MaxRetries) VALUES (@Q, @T, @P, @N, 3);",
            ("@Q", id), ("@T", _t.TenantId), ("@P", projectId), ("@N", FixedTestData.UniqueName(label)));
        return id;
    }

    /// <summary>Inserts a workflow (project optional) with one version and one Running run.</summary>
    private async Task<(Guid WorkflowId, Guid RunId)> NewWorkflowWithRunAsync(Guid? projectId)
    {
        Guid w = Guid.NewGuid(), v = Guid.NewGuid(), r = Guid.NewGuid();
        await ExecAsync(
            @"INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
              VALUES (@W, @T, @N, 'membership test', @U, SYSUTCDATETIME(), @P);
              INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
              VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());
              INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
              VALUES (@R, @T, @V, NULL, 'Running', @Rs, SYSUTCDATETIME(), NULL);",
            ("@W", w), ("@T", _t.TenantId), ("@N", $"mem-{w:N}"), ("@U", _t.Users["Admin"]), ("@P", projectId), ("@V", v), ("@R", r), ("@Rs", r.ToString()));
        return (w, r);
    }
}
