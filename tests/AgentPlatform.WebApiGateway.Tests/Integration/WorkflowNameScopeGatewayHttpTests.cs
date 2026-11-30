// File: WorkflowNameScopeGatewayHttpTests.cs
// build-workflow-names-per-project: workflow names are now unique inside a project, so two projects of one tenant can each hold
// a workflow with the SAME name. Through the real Platform API host, the real JWT validation, the real personas and the real
// database (no fakes), with that duplicate present this proves the Gateway read models stay unambiguous and access-scoped:
//   * the run list and the run detail attribute each run to its own workflow and project and carry the project name;
//   * the approval inbox does the same (projectId and projectName on each task);
//   * project metrics count only the project's own workflow and runs;
//   * a caller who is a member of project A only never receives project B's runs, tasks or project name (the body is searched
//     for B's name), and a run in B answers with the same 404 as a missing run;
//   * creating the same name in project A as a hidden project B holds succeeds, a collision inside A is the generic 409, and the
//     collision answer is byte-identical whether or not B also holds the name (the cross-project existence oracle is gone).
// Queue step 16: the tests work in the fixed Test Main tenant (shared, parallel): every project, workflow and name is unique to the test and carries the "tst-" prefix, and each assertion reads the
// test's own runs, tasks and projects by id.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Gateway read models and name scope with duplicate workflow names across projects; see this file's header.</summary>
public sealed class WorkflowNameScopeGatewayHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private const string GenericMessage = "That name is not available. Choose a different name.";

    private readonly WebApplicationFactory<Program> _factory;
    private PersonaTenant _t = null!;
    private string _sharedName = null!, _projectAName = null!, _projectBName = null!;
    private Guid _projectA, _projectB, _wfA, _wfB, _runA1, _runA2, _runB, _taskA, _taskB;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Platform API host.</param>
    public WorkflowNameScopeGatewayHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>
    /// Seeds the Test Main tenant with projects A (Author and Approver are members) and B (nobody but the Admin reaches it), a workflow
    /// with the identical name in each, two completed runs in A, one failed run in B, and a pending approval task on a run per project.
    /// </summary>
    public async Task InitializeAsync()
    {
        _t = await PersonaTenant.CreateAsync();
        var tag = Guid.NewGuid().ToString("N")[..10];
        _sharedName = "tst-invoice-approval-" + tag;
        _projectAName = "tst-finance-" + tag;
        _projectBName = "tst-legal-secret-" + tag;
        _projectA = Guid.NewGuid();
        _projectB = Guid.NewGuid();
        await InsertProjectAsync(_projectA, _projectAName);
        await InsertProjectAsync(_projectB, _projectBName);
        foreach (var persona in new[] { "Author", "Approver" })
        {
            await ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;",
                ("@P", _projectA), ("@U", _t.Users[persona]), ("@T", _t.TenantId), ("@R", persona));
        }

        var (wfA, versionA) = await InsertWorkflowAsync(_projectA);
        var (wfB, versionB) = await InsertWorkflowAsync(_projectB);
        _wfA = wfA;
        _wfB = wfB;
        _runA1 = await InsertRunAsync(versionA, "Completed");
        _runA2 = await InsertRunAsync(versionA, "Completed");
        _runB = await InsertRunAsync(versionB, "Failed");
        _taskA = await InsertApprovalAsync(await InsertRunAsync(versionA, "Running"));
        _taskB = await InsertApprovalAsync(await InsertRunAsync(versionB, "Running"));
    }

    /// <summary>Nothing to clean up: the rows are unique to this test and carry the "tst-" prefix; the shared tenant is cleaned by the sweep.</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>An Admin sees every run; each of the same-named workflows' runs carries its own workflow id, project id and project name.</summary>
    [Fact]
    public async Task RunList_Admin_EachRunIsAttributedToItsOwnWorkflowAndProject()
    {
        var reply = await GetAsync("Admin", "/api/v1/runs?pageSize=200");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var rows = reply.Json.GetProperty("items").EnumerateArray().ToList();
        var a1 = Row(rows, _runA1);
        var b = Row(rows, _runB);
        Assert.Equal(_wfA, a1.GetProperty("workflowId").GetGuid());
        Assert.Equal(_sharedName, a1.GetProperty("workflowName").GetString());
        Assert.Equal(_projectA, a1.GetProperty("projectId").GetGuid());
        Assert.Equal(_projectAName, a1.GetProperty("projectName").GetString());
        Assert.Equal(_wfB, b.GetProperty("workflowId").GetGuid());
        Assert.Equal(_sharedName, b.GetProperty("workflowName").GetString());
        Assert.Equal(_projectB, b.GetProperty("projectId").GetGuid());
        Assert.Equal(_projectBName, b.GetProperty("projectName").GetString());
        Assert.Equal(_wfA, Row(rows, _runA2).GetProperty("workflowId").GetGuid());
    }

    /// <summary>A member of A only sees A's runs; B's runs and B's project name never appear anywhere in the body.</summary>
    [Fact]
    public async Task RunList_MemberOfAOnly_NeverSeesProjectBRunsOrName()
    {
        var reply = await GetAsync("Author", "/api/v1/runs?pageSize=200");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var items = reply.Json.GetProperty("items").EnumerateArray().ToList();
        var ids = items.Select(r => r.GetProperty("runId").GetString()).ToList();
        Assert.Contains(_runA1.ToString(), ids);
        Assert.Contains(_runA2.ToString(), ids);
        Assert.DoesNotContain(_runB.ToString(), ids);
        Assert.DoesNotContain(_projectBName, reply.Body);
        Assert.DoesNotContain(_projectB.ToString(), reply.Body, StringComparison.OrdinalIgnoreCase);
        // The shared tenant has other tests' runs too: the member sees this test's two same-named workflows only through project A.
        Assert.All(items.Where(r => r.GetProperty("workflowId").GetGuid() == _wfA || r.GetProperty("workflowId").GetGuid() == _wfB), r => Assert.Equal(_projectAName, r.GetProperty("projectName").GetString()));
    }

    /// <summary>Run detail: a member gets A's run with its project name; B's run is the same 404 as a missing run; an Admin reads B's run with B's name.</summary>
    [Fact]
    public async Task RunDetail_MemberOfAOnly_OwnRunWithProjectName_OtherProjectRunIsTheMissingRun404()
    {
        var own = await GetAsync("Author", $"/api/v1/runs/{_runA1}");
        var hidden = await GetAsync("Author", $"/api/v1/runs/{_runB}");
        var missing = await GetAsync("Author", $"/api/v1/runs/{Guid.NewGuid()}");
        var admin = await GetAsync("Admin", $"/api/v1/runs/{_runB}");

        Assert.Equal(HttpStatusCode.OK, own.Status);
        Assert.Equal(_projectAName, own.Json.GetProperty("projectName").GetString());
        Assert.Equal(_wfA, own.Json.GetProperty("workflowId").GetGuid());
        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        Assert.Equal(HttpStatusCode.NotFound, missing.Status);
        Assert.DoesNotContain(_projectBName, hidden.Body);
        Assert.Equal(HttpStatusCode.OK, admin.Status);
        Assert.Equal(_projectBName, admin.Json.GetProperty("projectName").GetString());
    }

    /// <summary>The approval inbox: an Admin sees both tasks, each on its own project; a member of A sees only A's task, and B's project name is nowhere in the body.</summary>
    [Fact]
    public async Task ApprovalInbox_EachTaskCarriesItsOwnProject_AndAMemberNeverSeesBsNameOrTask()
    {
        var admin = await GetAsync("Admin", "/api/v1/approvals");
        var member = await GetAsync("Approver", "/api/v1/approvals");

        Assert.Equal(HttpStatusCode.OK, admin.Status);
        var adminRows = admin.Json.GetProperty("items").EnumerateArray().ToList();
        var taskA = adminRows.Single(r => r.GetProperty("taskId").GetString() == _taskA.ToString());
        var taskB = adminRows.Single(r => r.GetProperty("taskId").GetString() == _taskB.ToString());
        Assert.Equal(_wfA, taskA.GetProperty("workflowId").GetGuid());
        Assert.Equal(_projectA, taskA.GetProperty("projectId").GetGuid());
        Assert.Equal(_projectAName, taskA.GetProperty("projectName").GetString());
        Assert.Equal(_sharedName, taskA.GetProperty("workflowName").GetString());
        Assert.Equal(_wfB, taskB.GetProperty("workflowId").GetGuid());
        Assert.Equal(_projectB, taskB.GetProperty("projectId").GetGuid());
        Assert.Equal(_projectBName, taskB.GetProperty("projectName").GetString());

        Assert.Equal(HttpStatusCode.OK, member.Status);
        var memberIds = member.Json.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("taskId").GetString()).ToList();
        Assert.Contains(_taskA.ToString(), memberIds);
        Assert.DoesNotContain(_taskB.ToString(), memberIds);
        Assert.DoesNotContain(_projectBName, member.Body);
        Assert.DoesNotContain(_projectB.ToString(), member.Body, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Approval detail of B's task is the same 404 as a missing task for a member of A; for the Admin it names project B.</summary>
    [Fact]
    public async Task ApprovalDetail_OtherProjectTask_IsTheMissingTask404_ForAMember()
    {
        var hidden = await GetAsync("Approver", $"/api/v1/approvals/{_taskB}");
        var missing = await GetAsync("Approver", $"/api/v1/approvals/{Guid.NewGuid()}");
        var own = await GetAsync("Approver", $"/api/v1/approvals/{_taskA}");
        var admin = await GetAsync("Admin", $"/api/v1/approvals/{_taskB}");

        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        Assert.Equal(missing.Status, hidden.Status);
        Assert.DoesNotContain(_projectBName, hidden.Body);
        Assert.Equal(HttpStatusCode.OK, own.Status);
        Assert.Equal(_projectAName, own.Json.GetProperty("task").GetProperty("projectName").GetString());
        Assert.Equal(_projectBName, admin.Json.GetProperty("task").GetProperty("projectName").GetString());
    }

    /// <summary>Project metrics count only the project's own same-named workflow and its own runs.</summary>
    [Fact]
    public async Task ProjectMetrics_CountOnlyTheProjectsOwnWorkflowAndRuns()
    {
        var a = await GetAsync("Admin", $"/api/v1/projects/{_projectA}/metrics");
        var b = await GetAsync("Admin", $"/api/v1/projects/{_projectB}/metrics");

        Assert.Equal(HttpStatusCode.OK, a.Status);
        Assert.Equal(1, a.Json.GetProperty("workflowCount").GetInt32());
        Assert.Equal(2, a.Json.GetProperty("runs").GetProperty("completed").GetInt32());
        Assert.Equal(0, a.Json.GetProperty("runs").GetProperty("failed").GetInt32());
        Assert.Equal(1, b.Json.GetProperty("workflowCount").GetInt32());
        Assert.Equal(0, b.Json.GetProperty("runs").GetProperty("completed").GetInt32());
        Assert.Equal(1, b.Json.GetProperty("runs").GetProperty("failed").GetInt32());
    }

    /// <summary>The oracle is gone: a member of A creates a name project B already holds and succeeds; a second create in A is the generic 409.</summary>
    [Fact]
    public async Task WorkflowCreate_SameNameAsHiddenProjectsWorkflow_Succeeds_InsideOwnProjectItIsTheGeneric409()
    {
        var name = _sharedName + "-new";
        await InsertWorkflowNamedAsync(_projectB, name);

        var first = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name, projectId = _projectA });
        var second = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name, projectId = _projectA });

        Assert.Equal(HttpStatusCode.Created, first.Status);
        AssertGeneric409(second, name);
    }

    /// <summary>
    /// The collision answer a member gets for a clash inside project A is identical (same status, message, code, shape) whether or not the
    /// hidden project B also holds the name: nothing about B can be inferred from it.
    /// </summary>
    [Fact]
    public async Task CollisionAnswerInsideOwnProject_IsIdentical_WhetherOrNotAHiddenProjectAlsoHoldsTheName()
    {
        var onlyInA = "Only-In-A-" + Guid.NewGuid().ToString("N")[..8];
        var inBoth = "In-Both-" + Guid.NewGuid().ToString("N")[..8];
        await InsertWorkflowNamedAsync(_projectA, onlyInA);
        await InsertWorkflowNamedAsync(_projectA, inBoth);
        await InsertWorkflowNamedAsync(_projectB, inBoth);

        var a = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name = onlyInA, projectId = _projectA });
        var b = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name = inBoth, projectId = _projectA });

        AssertGeneric409(a, onlyInA);
        AssertGeneric409(b, inBoth);
        Assert.Equal(a.Body, b.Body);
    }

    /// <summary>Renaming inside A onto a name only B holds succeeds (204); onto a name A holds is the generic 409.</summary>
    [Fact]
    public async Task WorkflowRename_OntoHiddenProjectsName_Succeeds_OntoOwnProjectsName_IsTheGeneric409()
    {
        var (mine, _) = await InsertWorkflowAsync(_projectA, "Mine-" + Guid.NewGuid().ToString("N")[..8]);
        var otherInA = "Peer-" + Guid.NewGuid().ToString("N")[..8];
        var onlyInB = "Hidden-" + Guid.NewGuid().ToString("N")[..8];
        await InsertWorkflowNamedAsync(_projectA, otherInA);
        await InsertWorkflowNamedAsync(_projectB, onlyInB);

        var toHidden = await SendAsync("Author", HttpMethod.Put, $"/api/v1/workflows/{mine}", new { name = onlyInB, description = (string?)null });
        var toOwn = await SendAsync("Author", HttpMethod.Put, $"/api/v1/workflows/{mine}", new { name = otherInA, description = (string?)null });

        Assert.Equal(HttpStatusCode.NoContent, toHidden.Status);
        AssertGeneric409(toOwn, otherInA);
    }

    /// <summary>The workflow list names each project; a member sees only A's entry with A's name and never B's.</summary>
    [Fact]
    public async Task WorkflowList_CarriesProjectName_AndAMemberNeverReceivesBsName()
    {
        var admin = await GetAsync("Admin", "/api/v1/workflows");
        var member = await GetAsync("Author", "/api/v1/workflows");

        var adminRows = admin.Json.EnumerateArray().Where(r => r.GetProperty("name").GetString() == _sharedName).ToList();
        Assert.Equal(2, adminRows.Count);
        Assert.Equal(_projectAName, adminRows.Single(r => r.GetProperty("workflowId").GetGuid() == _wfA).GetProperty("projectName").GetString());
        Assert.Equal(_projectBName, adminRows.Single(r => r.GetProperty("workflowId").GetGuid() == _wfB).GetProperty("projectName").GetString());
        var memberRows = member.Json.EnumerateArray().Where(r => r.GetProperty("name").GetString() == _sharedName).ToList();
        Assert.Equal(_wfA, Assert.Single(memberRows).GetProperty("workflowId").GetGuid());
        Assert.DoesNotContain(_projectBName, member.Body);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>One response with its parsed JSON.</summary>
    private sealed record Reply(HttpStatusCode Status, string Body, JsonElement Json);

    /// <summary>Asserts the generic workflow-collision 409: fixed message, fixed code, no name, no project id, no tenant id.</summary>
    /// <param name="reply">The response.</param>
    /// <param name="name">The name that clashed.</param>
    private void AssertGeneric409(Reply reply, string name)
    {
        Assert.Equal(HttpStatusCode.Conflict, reply.Status);
        Assert.Equal(GenericMessage, reply.Json.GetProperty("error").GetString());
        Assert.Equal("name_not_available", reply.Json.GetProperty("code").GetString());
        Assert.DoesNotContain(name, reply.Body);
        Assert.DoesNotContain(_projectB.ToString(), reply.Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_projectBName, reply.Body);
        Assert.DoesNotContain(_t.TenantId.ToString(), reply.Body, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Finds the run row with the given id.</summary>
    private static JsonElement Row(List<JsonElement> rows, Guid runId) =>
        rows.Single(r => string.Equals(r.GetProperty("runId").GetString(), runId.ToString(), StringComparison.OrdinalIgnoreCase));

    /// <summary>GETs a path as a persona.</summary>
    private Task<Reply> GetAsync(string persona, string path) => SendAsync(persona, HttpMethod.Get, path, null);

    /// <summary>Sends one request as a persona of the throwaway tenant.</summary>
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
        var trimmed = text.TrimStart();
        var json = trimmed.StartsWith('{') || trimmed.StartsWith('[') ? JsonDocument.Parse(text).RootElement.Clone() : default;
        return new Reply(response.StatusCode, text, json);
    }

    /// <summary>Inserts a project of the throwaway tenant.</summary>
    private Task InsertProjectAsync(Guid id, string name) =>
        ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", _t.TenantId), ("@N", name), ("@U", _t.Users["Admin"]));

    /// <summary>Inserts a workflow (default: the shared name) and one version in the project.</summary>
    private async Task<(Guid WorkflowId, Guid VersionId)> InsertWorkflowAsync(Guid projectId, string? name = null)
    {
        var workflowId = await InsertWorkflowNamedAsync(projectId, name ?? _sharedName);
        var versionId = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt) VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());",
            ("@V", versionId), ("@W", workflowId), ("@U", _t.Users["Admin"]));
        return (workflowId, versionId);
    }

    /// <summary>Inserts a workflow definition with a given name in a project.</summary>
    private async Task<Guid> InsertWorkflowNamedAsync(Guid projectId, string name)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, @U, SYSUTCDATETIME(), @P);",
            ("@W", id), ("@T", _t.TenantId), ("@N", name), ("@U", _t.Users["Admin"]), ("@P", projectId));
        return id;
    }

    /// <summary>Inserts a run of a workflow version in the given status.</summary>
    private async Task<Guid> InsertRunAsync(Guid versionId, string status)
    {
        var runId = Guid.NewGuid();
        var terminal = status is "Completed" or "Failed";
        await ExecAsync($"INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt) VALUES (@R, @T, @V, NULL, @S, @Rs, SYSUTCDATETIME(), {(terminal ? "SYSUTCDATETIME()" : "NULL")});",
            ("@R", runId), ("@T", _t.TenantId), ("@V", versionId), ("@S", status), ("@Rs", runId.ToString()));
        return runId;
    }

    /// <summary>Inserts a pending approval task assigned to the Approver role for a run.</summary>
    private async Task<Guid> InsertApprovalAsync(Guid runId)
    {
        var taskId = Guid.NewGuid();
        await ExecAsync("INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, CreatedAt) VALUES (@K, @R, 'gate', 'Pending', 'role:Approver', DATEADD(hour, 1, SYSUTCDATETIME()), SYSUTCDATETIME());",
            ("@K", taskId), ("@R", runId));
        return taskId;
    }

    /// <summary>Executes one parameterized statement.</summary>
    private static async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }
}
