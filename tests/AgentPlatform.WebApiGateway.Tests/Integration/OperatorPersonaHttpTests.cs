// File: OperatorPersonaHttpTests.cs
// HTTP-level proof of the Operator persona (migration 0080) through the real Gateway host, real JWT validation, the real permission handler over the database personas and the real project
// access policy (never a fake): the fixed Test Main Operator (FixedTestData.Users.MainOperator, which holds only workflows.view, runs.view, runs.start, runs.cancel and queues.manage) is
//   * refused with 403 on the authoring route (workflow create), on publish (tool and agent version publish), on promote and on approval resolve;
//   * answered with the SAME 404 a missing id gets for a run and for a queue item of a project it is not a member of;
//   * allowed to list runs, start a run, cancel a run and add a queue item in a project where it holds a membership with the Operator persona.
// Nothing here changes a fixed user, tenant or persona: the test only inserts its own project A (Operator is a member), project B (no members), their queues, workflows (with a version and a
// Running run each) and one promotion, all named with the tst- prefix, and removes them by id in DisposeAsync. No lock is held: Test Main is the shared read-mostly tenant, the rows are unique to
// this class, and the stale-run janitor of TestSupport is told about the workflows (RegisterWorkflow) so a run this test started cannot linger against the tenant's active-run quota.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Operator persona over HTTP; see this file's header.</summary>
public sealed class OperatorPersonaHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private static readonly Regex GuidPattern = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);

    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;
    private readonly List<Guid> _workflows = new();
    private readonly List<Guid> _projects = new();
    private readonly List<Guid> _queues = new();
    private Guid _projectA, _projectB, _queueA, _queueB;
    private Guid _workflowA, _versionA, _runA, _runB;

    /// <summary>A reply reduced to what the assertions need.</summary>
    /// <param name="Status">The HTTP status.</param>
    /// <param name="Text">The body text.</param>
    private sealed record Reply(HttpStatusCode Status, string Text);

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public OperatorPersonaHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Seeds project A (Operator member) and B (no members) with a queue, a workflow, a version and a Running run each; promotes A's workflow to Dev.</summary>
    /// <remarks>Steps: 1. Make sure the fixed data exists. 2. Insert the two projects and the Operator membership in A. 3. Insert a queue per project. 4. Insert a workflow, version and run per project. 5. Promote A's workflow.</remarks>
    public async Task InitializeAsync()
    {
        await FixedTestData.EnsureAsync();
        _projectA = await NewProjectAsync("opa");
        _projectB = await NewProjectAsync("opb");
        await ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = N'Operator';",
            ("@P", _projectA), ("@U", FixedTestData.Users.MainOperator), ("@T", FixedTestData.TestMain));
        _queueA = await NewQueueAsync("opqa", _projectA);
        _queueB = await NewQueueAsync("opqb", _projectB);
        (_workflowA, _versionA, _runA) = await NewWorkflowWithRunAsync(_projectA);
        (_, _, _runB) = await NewWorkflowWithRunAsync(_projectB);
        await ExecAsync("INSERT INTO registry.WorkflowPromotions (WorkflowId, Environment, PromotedVersionId) VALUES (@W, 'Dev', @V);", ("@W", _workflowA), ("@V", _versionA));
    }

    /// <summary>Removes every row this class inserted (and the runs the start-run test created), by id.</summary>
    /// <remarks>Steps: 1. Delete run children and runs of the class's workflows. 2. Delete promotions, versions and workflows. 3. Delete queue items, queues, memberships and projects. A refusal is traced, never thrown, so the test result is not hidden.</remarks>
    public async Task DisposeAsync()
    {
        var workflows = string.Join(", ", _workflows.Select(g => "'" + g.ToString("D") + "'"));
        var queues = string.Join(", ", _queues.Select(g => "'" + g.ToString("D") + "'"));
        var projects = string.Join(", ", _projects.Select(g => "'" + g.ToString("D") + "'"));
        if (workflows.Length == 0)
        {
            return;
        }

        var runs = "SELECT r.RunId FROM execution.RunHistory r JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = r.WorkflowVersionId WHERE v.WorkflowId IN (" + workflows + ")";
        var statements = new List<string>
        {
            "DELETE FROM execution.RunCancellationRequests WHERE RunId IN (" + runs + ");",
            "DELETE FROM execution.RunInputs WHERE RunId IN (" + runs + ");",
            "DELETE FROM execution.RunOutputs WHERE RunId IN (" + runs + ");",
            "DELETE FROM execution.NodeExecutionLog WHERE RunId IN (" + runs + ");",
            "UPDATE execution.RunHistory SET RerunOfRunId = NULL WHERE RunId IN (" + runs + ");",
            "DELETE FROM execution.RunHistory WHERE RunId IN (" + runs + ");",
            "DELETE FROM registry.PromotionHistory WHERE WorkflowId IN (" + workflows + ");",
            "DELETE FROM registry.WorkflowPromotions WHERE WorkflowId IN (" + workflows + ");",
            "DELETE FROM registry.WorkflowVersions WHERE WorkflowId IN (" + workflows + ");",
            "DELETE FROM registry.WorkflowDefinitions WHERE WorkflowId IN (" + workflows + ");",
            "DELETE FROM queues.QueueItems WHERE QueueId IN (" + queues + ");",
            "DELETE FROM queues.WorkQueues WHERE QueueId IN (" + queues + ");",
            "DELETE FROM projects.ProjectMembers WHERE ProjectId IN (" + projects + ");",
            "DELETE FROM projects.Projects WHERE ProjectId IN (" + projects + ");",
        };
        foreach (var statement in statements)
        {
            try
            {
                await ExecAsync(statement);
            }
            catch (SqlException ex)
            {
                System.Diagnostics.Trace.TraceWarning($"Operator test cleanup statement refused (SQL error {ex.Number}): {ex.Message}");
            }
        }
    }

    // ---------------------------------------------------------------- 403: what the Operator may not do

    /// <summary>The Operator holds no authoring, publish, promote or approval permission: each route is 403 whatever the target.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="template">The path with {0} for a fresh id.</param>
    /// <param name="body">The JSON body kind: "workflow", "promote", "resolve" or "none".</param>
    [Theory]
    [InlineData("POST", "/api/v1/workflows", "workflow")]
    [InlineData("POST", "/api/v1/workflows/versions/{0}/promote", "promote")]
    [InlineData("POST", "/api/v1/tools/versions/{0}/publish", "none")]
    [InlineData("POST", "/api/v1/agents/versions/{0}/publish", "none")]
    [InlineData("POST", "/api/v1/approvals/{0}/resolve", "resolve")]
    public async Task Operator_IsForbidden_OnAuthoringPublishPromoteAndApprovalResolve(string method, string template, string body)
    {
        var path = string.Format(template, body == "promote" ? _versionA : Guid.NewGuid());
        object? content = body switch
        {
            "workflow" => new { name = FixedTestData.UniqueName("op-wf"), description = (string?)null, projectId = (Guid?)_projectA },
            "promote" => new { environment = "Dev" },
            "resolve" => new ResolveApprovalHttpRequest("approved", null),
            _ => null,
        };

        var reply = await SendAsync(new HttpMethod(method), path, content);

        Assert.Equal(HttpStatusCode.Forbidden, reply.Status);
    }

    // ---------------------------------------------------------------- 404: a project the Operator is not a member of

    /// <summary>A run of a project the Operator is not a member of is the same 404 as a missing run (read and cancel).</summary>
    [Fact]
    public async Task Operator_RunOfNonMemberProject_IsTheSame404AsAMissingRun()
    {
        foreach (var (method, suffix) in new[] { (HttpMethod.Get, string.Empty), (HttpMethod.Post, "/cancel") })
        {
            var hidden = await SendAsync(method, $"/api/v1/runs/{_runB}{suffix}", method == HttpMethod.Post ? new { } : null);
            var missing = await SendAsync(method, $"/api/v1/runs/{Guid.NewGuid()}{suffix}", method == HttpMethod.Post ? new { } : null);
            Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
            Assert.Equal(Normalise(missing), Normalise(hidden));
        }
    }

    /// <summary>A queue (and so its items) of a project the Operator is not a member of is the same 404 as a missing queue, for reading and for adding an item.</summary>
    [Fact]
    public async Task Operator_QueueItemOfNonMemberProject_IsTheSame404AsAMissingQueue()
    {
        var item = new { specificContentJson = "{}", reference = (string?)null, priority = 1, dueDate = (DateTime?)null };
        var hiddenRead = await SendAsync(HttpMethod.Get, $"/api/v1/queues/{_queueB}/items", null);
        var missingRead = await SendAsync(HttpMethod.Get, $"/api/v1/queues/{Guid.NewGuid()}/items", null);
        var hiddenAdd = await SendAsync(HttpMethod.Post, $"/api/v1/queues/{_queueB}/items", item);
        var missingAdd = await SendAsync(HttpMethod.Post, $"/api/v1/queues/{Guid.NewGuid()}/items", item);

        Assert.Equal(HttpStatusCode.NotFound, hiddenRead.Status);
        Assert.Equal(Normalise(missingRead), Normalise(hiddenRead));
        Assert.Equal(HttpStatusCode.NotFound, hiddenAdd.Status);
        Assert.Equal(Normalise(missingAdd), Normalise(hiddenAdd));
    }

    // ---------------------------------------------------------------- success: where the Operator is a member

    /// <summary>The Operator lists runs and sees the run of its own project but not the one of the project it is not a member of.</summary>
    [Fact]
    public async Task Operator_ListsRuns_OfItsOwnProjectOnly()
    {
        var reply = await SendAsync(HttpMethod.Get, "/api/v1/runs?pageSize=200", null);

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var root = JsonDocument.Parse(reply.Text).RootElement;
        var items = root.TryGetProperty("items", out var i) ? i : root;
        var ids = items.EnumerateArray().Select(r => Guid.Parse(GuidPattern.Match(r.GetProperty("runId").GetString()!).Value)).ToList();
        Assert.Contains(_runA, ids);
        Assert.DoesNotContain(_runB, ids);
    }

    /// <summary>The Operator starts a run of a promoted workflow in its project and cancels the Running run of that project.</summary>
    [Fact]
    public async Task Operator_StartsAndCancelsRuns_InAProjectItIsAMemberOf()
    {
        var started = await SendAsync(HttpMethod.Post, "/api/v1/runs", new StartRunHttpRequest(_workflowA.ToString(), "{}"));
        var cancelled = await SendAsync(HttpMethod.Post, $"/api/v1/runs/{_runA}/cancel", new { });

        Assert.True((int)started.Status is >= 200 and < 300, $"start run answered {(int)started.Status}: {started.Text}");
        Assert.True((int)cancelled.Status is >= 200 and < 300, $"cancel run answered {(int)cancelled.Status}: {cancelled.Text}");
    }

    /// <summary>The Operator adds an item to a queue of its project (201 Created).</summary>
    [Fact]
    public async Task Operator_AddsAQueueItem_InAProjectItIsAMemberOf()
    {
        var reply = await SendAsync(HttpMethod.Post, $"/api/v1/queues/{_queueA}/items", new { specificContentJson = "{\"k\":1}", reference = FixedTestData.UniqueName("ref"), priority = 1, dueDate = (DateTime?)null });

        Assert.Equal(HttpStatusCode.Created, reply.Status);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Sends a request as the fixed Main Operator with an identity-only dev token and a fresh Idempotency-Key.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The path and query.</param>
    /// <param name="body">A JSON body, or null.</param>
    /// <returns>The status and body text.</returns>
    /// <remarks>Steps: 1. Get a dev token for the Operator in Test Main. 2. Send the request. 3. Read the body text.</remarks>
    private async Task<Reply> SendAsync(HttpMethod method, string path, object? body)
    {
        using var client = _factory.CreateClient();
        var tokenResponse = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(FixedTestData.Users.MainOperator, FixedTestData.TestMain));
        tokenResponse.EnsureSuccessStatusCode();
        var token = (await tokenResponse.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await client.SendAsync(request);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Reduces a problem reply to its status and title with ids masked (the trace id differs per request).</summary>
    /// <param name="reply">The reply.</param>
    /// <returns>"status|title".</returns>
    private static string Normalise(Reply reply)
    {
        var title = JsonDocument.Parse(reply.Text).RootElement.GetProperty("title").GetString() ?? string.Empty;
        return $"{(int)reply.Status}|{GuidPattern.Replace(title, "{id}")}";
    }

    /// <summary>Executes a parameterized statement against the test database.</summary>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Name and value pairs.</param>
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

    /// <summary>Inserts an active project in Test Main with a tst- name and remembers it for cleanup.</summary>
    /// <param name="label">The readable label.</param>
    /// <returns>The project id.</returns>
    private async Task<Guid> NewProjectAsync(string label)
    {
        var id = Guid.NewGuid();
        _projects.Add(id);
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", FixedTestData.TestMain), ("@N", FixedTestData.UniqueName(label)), ("@U", FixedTestData.Users.MainAdmin));
        return id;
    }

    /// <summary>Inserts a queue in Test Main (in a project) and remembers it for cleanup.</summary>
    /// <param name="label">The readable label.</param>
    /// <param name="projectId">The queue's project.</param>
    /// <returns>The queue id.</returns>
    private async Task<Guid> NewQueueAsync(string label, Guid projectId)
    {
        var id = Guid.NewGuid();
        _queues.Add(id);
        await ExecAsync("INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name, MaxRetries) VALUES (@Q, @T, @P, @N, 3);",
            ("@Q", id), ("@T", FixedTestData.TestMain), ("@P", projectId), ("@N", FixedTestData.UniqueName(label)));
        return id;
    }

    /// <summary>Inserts a workflow in a project with one version and one Running run; registers the workflow with the stale-run janitor and for cleanup.</summary>
    /// <param name="projectId">The workflow's project.</param>
    /// <returns>The workflow, version and run ids.</returns>
    private async Task<(Guid WorkflowId, Guid VersionId, Guid RunId)> NewWorkflowWithRunAsync(Guid projectId)
    {
        Guid w = TestSupport.RegisterWorkflow(Guid.NewGuid()), v = Guid.NewGuid(), r = Guid.NewGuid();
        _workflows.Add(w);
        await ExecAsync(
            @"INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
              VALUES (@W, @T, @N, 'operator test', @U, SYSUTCDATETIME(), @P);
              INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
              VALUES (@V, @W, 1, @G, HASHBYTES('SHA2_256', @G), 'Draft', @U, SYSUTCDATETIME());
              INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
              VALUES (@R, @T, @V, NULL, 'Running', @Rs, SYSUTCDATETIME(), NULL);",
            ("@W", w), ("@T", FixedTestData.TestMain), ("@N", FixedTestData.UniqueName("op-wf")), ("@U", FixedTestData.Users.MainAdmin), ("@P", projectId), ("@V", v), ("@R", r), ("@Rs", r.ToString()), ("@G", "{\"StartNodeId\":\"a\",\"Nodes\":[{\"NodeId\":\"a\",\"NodeType\":\"terminal\",\"DisplayName\":null,\"Properties\":{}}],\"Edges\":[]}"));
        return (w, v, r);
    }
}
