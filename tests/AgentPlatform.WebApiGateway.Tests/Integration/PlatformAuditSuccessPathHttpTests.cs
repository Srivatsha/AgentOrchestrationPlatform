// File: PlatformAuditSuccessPathHttpTests.cs
// build-platform-audit QA-01 (and PA-F10): the SUCCESS paths of the audited routes over the REAL Platform API host, real tokens, real personas and the
// real audit store. Every action is performed for real (no empty bodies, no random ids) and each asserts exactly ONE Granted row of its type for the
// test's unique User-Agent marker, with the tenant, the project (where the action has one), the principal, the persona at the time, the typed ids and
// the declared attributes; where the action has a domain refusal (maker-checker, the webhook secret) that refusal's Denied row is asserted too.
// Areas: workflows (create, update, delete, draft save, restore, promote with its maker-checker refusal, rollback, triggers and the webhook), Workflow
// Studio chat sessions, runs (start, cancel, run again), queues (create, add item, re-queue), catalog (agent create, publish, archive; connector
// definition version publish with its maker-checker refusal; connection create and archive), LLM routing, settings and keys, secret health, and the
// artifact settings.
// Queue step 16: every test holds the fixed Test Settings tenant through HeldTenants (InitializeAsync and DisposeAsync): the success paths change personas, memberships, settings and keys of the tenant
// (the lock's reset restores them), and the checker is the fixed Maker+Checker user granted the Admin persona. Workflow, agent, queue, definition and connection names carry the "tst-" prefix, and every
// audit read is scoped by the request's unique User-Agent marker.

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Workflow, run and approval helpers over HTTP shared by the platform-audit tests.</summary>
internal static class AuditFlows
{
    /// <summary>A one-node graph (a terminal start node) that saves and promotes.</summary>
    public static readonly object Graph = new
    {
        startNodeId = "start",
        nodes = new[] { new { nodeId = "start", nodeType = "terminal", displayName = "Start", properties = new Dictionary<string, string>() } },
        edges = Array.Empty<object>(),
    };

    /// <summary>Parses a response body.</summary>
    /// <param name="response">The response.</param>
    /// <returns>The root element.</returns>
    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    /// <summary>Gives the client a fresh Idempotency-Key (a repeated key replays the first answer).</summary>
    /// <param name="client">The client.</param>
    public static void FreshKey(HttpClient client)
    {
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
    }

    /// <summary>Asserts a status, with the body in the message.</summary>
    /// <param name="expected">The expected status.</param>
    /// <param name="response">The response.</param>
    /// <param name="what">What was attempted.</param>
    /// <returns>A task.</returns>
    public static async Task ExpectAsync(HttpStatusCode expected, HttpResponseMessage response, string what)
    {
        if (response.StatusCode != expected)
        {
            Assert.Fail($"{what}: expected {(int)expected}, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }
    }

    /// <summary>Creates a workflow over HTTP.</summary>
    /// <param name="client">The author.</param>
    /// <param name="name">The name.</param>
    /// <param name="projectId">The project, or null.</param>
    /// <returns>The workflow id.</returns>
    public static async Task<Guid> CreateWorkflowAsync(HttpClient client, string name, Guid? projectId)
    {
        using var created = await client.PostAsJsonAsync("/api/v1/workflows", new { name, description = "audit flow", projectId });
        await ExpectAsync(HttpStatusCode.Created, created, "create workflow");
        return (await JsonAsync(created)).GetProperty("workflowId").GetGuid();
    }

    /// <summary>Saves a draft version over HTTP.</summary>
    /// <param name="client">The author.</param>
    /// <param name="workflowId">The workflow.</param>
    /// <returns>The version id.</returns>
    public static async Task<Guid> SaveDraftAsync(HttpClient client, Guid workflowId)
    {
        using var saved = await client.PostAsJsonAsync($"/api/v1/workflows/{workflowId}/versions/draft", Graph);
        await ExpectAsync(HttpStatusCode.OK, saved, "save draft");
        return (await JsonAsync(saved)).GetProperty("workflowVersionId").GetGuid();
    }

    /// <summary>Promotes a version over HTTP.</summary>
    /// <param name="client">The approver (not the author).</param>
    /// <param name="versionId">The version.</param>
    /// <param name="environment">The environment.</param>
    /// <returns>The response.</returns>
    public static Task<HttpResponseMessage> PromoteAsync(HttpClient client, Guid versionId, string environment) =>
        client.PostAsJsonAsync($"/api/v1/workflows/versions/{versionId}/promote", new { environment });

    /// <summary>Creates a workflow in a project, saves a draft as the author and promotes it to Dev as the checker.</summary>
    /// <param name="author">The author.</param>
    /// <param name="checker">The approver.</param>
    /// <param name="projectId">The project.</param>
    /// <returns>The workflow and version ids.</returns>
    public static async Task<(Guid WorkflowId, Guid VersionId)> PromotedWorkflowAsync(HttpClient author, HttpClient checker, Guid projectId)
    {
        var workflow = await CreateWorkflowAsync(author, "audit-run-" + Guid.NewGuid().ToString("N")[..10], projectId);
        var version = await SaveDraftAsync(author, workflow);
        using var promoted = await PromoteAsync(checker, version, "Dev");
        await ExpectAsync(HttpStatusCode.NoContent, promoted, "promote to Dev");
        return (workflow, version);
    }

    /// <summary>Inserts a project in the tenant with SQL (no audit row of its own).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <returns>The project id.</returns>
    public static async Task<Guid> InsertProjectAsync(PersonaTenant tenant)
    {
        var project = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", project), ("@T", tenant.TenantId), ("@N", $"audit-flow-{project:N}"), ("@U", tenant.Users["Admin"]));
        return project;
    }

    /// <summary>Adds a member to a project with SQL.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="userId">The user.</param>
    /// <param name="role">The project role name.</param>
    /// <returns>A task.</returns>
    public static Task AddMemberAsync(PersonaTenant tenant, Guid projectId, Guid userId, string role = "Author") =>
        ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;",
            ("@P", projectId), ("@U", userId), ("@T", tenant.TenantId), ("@R", role));

    /// <summary>Runs a parameterized statement.</summary>
    /// <param name="sql">The SQL.</param>
    /// <param name="parameters">Its parameters.</param>
    /// <returns>A task.</returns>
    public static async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>The success paths of the audited routes; see this file's header.</summary>
public sealed class PlatformAuditSuccessPathHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private const string AllowedHost = "api.example.test";

    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _t = null!;
    private Guid _checker;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Platform API host.</param>
    public PlatformAuditSuccessPathHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Holds the fixed Test Settings tenant and a second Admin (the checker of maker-checker actions: the fixed Maker+Checker user granted the Admin persona).</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync();
        _t = _held.Tenant;
        _checker = await _held.SecondAsync("Admin");
    }

    /// <summary>Releases the held tenant (the audit table is append-only: the rows stay, and every read is scoped by a unique User-Agent marker).</summary>
    /// <returns>A task that completes when the lock is released.</returns>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    private static string Marker() => "audit-success/" + Guid.NewGuid().ToString("N");

    private async Task<HttpClient> ClientAsync(string persona, string marker)
    {
        var client = await _t.ClientAsync(_factory, persona);
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", marker);
        return client;
    }

    private async Task<HttpClient> CheckerAsync(string marker)
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(_checker, _t.TenantId));
        response.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", (await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", marker);
        return client;
    }

    /// <summary>Exactly one row of a type and outcome, made by the given user in the test tenant with a persona recorded.</summary>
    private AuditRow One(List<AuditRow> rows, string type, Guid userId, string outcome = "Granted")
    {
        var matches = rows.Where(r => r.EventType == type && r.Outcome == outcome).ToList();
        Assert.True(matches.Count == 1, $"Expected exactly one {outcome} {type} row, found {matches.Count}. Rows: {string.Join(", ", rows.Select(r => r.EventType + "/" + r.Outcome))}");
        var row = matches[0];
        Assert.Equal(_t.TenantId, row.TenantId);
        Assert.Equal("User", row.PrincipalType);
        Assert.Equal(userId, row.UserId);
        Assert.Equal("Admin", row.PersonaAtTime);
        return row;
    }

    private static void HasAttribute(AuditRow row, string name, object value) =>
        Assert.Contains($"\"{name}\":{JsonSerializer.Serialize(value)}", row.Attributes, StringComparison.OrdinalIgnoreCase);

    private static async Task<List<AuditRow>> RowsAsync(string marker, params string[] expectedTypes) =>
        (await AuditRows.WaitAsync(marker, r => expectedTypes.All(t => r.Any(x => x.EventType == t)))).Where(r => r.EventType != RequestAuditEventTypes.SessionFirstSeen).ToList();

    /// <summary>Workflows: create, update, draft save, maker-checker refusal, promote, rollback, restore, trigger create and enable, the webhook (Granted with
    /// the trigger's tenant, PA-F10; Denied with a wrong secret) and delete.</summary>
    [Fact]
    public async Task Workflows_EachSuccessfulAction_WritesOneGrantedRow()
    {
        var marker = Marker();
        var admin = _t.Users["Admin"];
        using var maker = await ClientAsync("Admin", marker);
        using var checker = await CheckerAsync(marker);
        var project = await AuditFlows.InsertProjectAsync(_t);

        var workflow = await AuditFlows.CreateWorkflowAsync(maker, "audit-wf-" + Guid.NewGuid().ToString("N")[..10], project);
        await AuditFlows.ExpectAsync(HttpStatusCode.NoContent, await maker.PutAsJsonAsync($"/api/v1/workflows/{workflow}", new { name = "audit-wf-" + Guid.NewGuid().ToString("N")[..10], description = "changed" }), "update workflow");
        var v1 = await AuditFlows.SaveDraftAsync(maker, workflow);
        // Dev needs no separate approver (ref.EnvironmentCodes); Prod does: the author's own promotion to Prod is the maker-checker refusal.
        using (var own = await AuditFlows.PromoteAsync(maker, v1, "Prod"))
        {
            Assert.True(own.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.Forbidden, "maker-checker refusal expected, got " + (int)own.StatusCode);
        }

        await AuditFlows.ExpectAsync(HttpStatusCode.NoContent, await AuditFlows.PromoteAsync(checker, v1, "Dev"), "promote v1 Dev");
        await AuditFlows.ExpectAsync(HttpStatusCode.NoContent, await AuditFlows.PromoteAsync(checker, v1, "Prod"), "promote v1 Prod");
        var v2 = await AuditFlows.SaveDraftAsync(maker, workflow);
        await AuditFlows.ExpectAsync(HttpStatusCode.NoContent, await AuditFlows.PromoteAsync(checker, v2, "Dev"), "promote v2 Dev");
        await AuditFlows.ExpectAsync(HttpStatusCode.NoContent, await checker.PostAsJsonAsync($"/api/v1/workflows/{workflow}/rollback", new { environment = "Dev" }), "rollback Dev");
        await AuditFlows.ExpectAsync(HttpStatusCode.OK, await maker.PostAsync($"/api/v1/workflows/{workflow}/versions/{v1}/restore", null), "restore v1");

        using var trigger = await maker.PostAsJsonAsync($"/api/v1/workflows/{workflow}/triggers", new { type = "Webhook" });
        await AuditFlows.ExpectAsync(HttpStatusCode.Created, trigger, "create trigger");
        var created = await AuditFlows.JsonAsync(trigger);
        var triggerId = created.GetProperty("trigger").GetProperty("triggerId").GetGuid();
        var secret = created.GetProperty("webhookSecret").GetString()!;
        await AuditFlows.ExpectAsync(HttpStatusCode.OK, await maker.PutAsJsonAsync($"/api/v1/workflows/{workflow}/triggers/{triggerId}/enabled", new { enabled = false }), "disable trigger");
        await AuditFlows.ExpectAsync(HttpStatusCode.OK, await maker.PutAsJsonAsync($"/api/v1/workflows/{workflow}/triggers/{triggerId}/enabled", new { enabled = true }), "enable trigger");

        using (var hook = _factory.CreateClient())
        {
            hook.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", marker);
            using var right = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/triggers/{triggerId}/webhook") { Content = new StringContent("{\"order\":1}", Encoding.UTF8, "application/json") };
            right.Headers.Add("X-Webhook-Secret", secret);
            right.Headers.Add("X-Idempotency-Key", Guid.NewGuid().ToString());
            await AuditFlows.ExpectAsync(HttpStatusCode.OK, await hook.SendAsync(right), "webhook with the right secret");
            using var wrong = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/triggers/{triggerId}/webhook") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            wrong.Headers.Add("X-Webhook-Secret", "not-the-secret");
            Assert.Equal(HttpStatusCode.Unauthorized, (await hook.SendAsync(wrong)).StatusCode);
        }

        var doomed = await AuditFlows.CreateWorkflowAsync(maker, "audit-del-" + Guid.NewGuid().ToString("N")[..10], project);
        await AuditFlows.ExpectAsync(HttpStatusCode.NoContent, await maker.DeleteAsync($"/api/v1/workflows/{doomed}"), "delete workflow");

        await AuditQueueProbe.WaitIdleAsync(_factory.Services);
        var rows = await RowsAsync(marker, "workflows.workflow.created", "workflows.workflow.deleted", "workflows.trigger.webhook-fired");

        var createdRows = rows.Where(r => r.EventType == "workflows.workflow.created").ToList();
        Assert.Equal(2, createdRows.Count);
        Assert.Contains(createdRows, r => r.WorkflowId == workflow && r.ProjectId == project && r.Outcome == "Granted");
        var updated = One(rows, "workflows.workflow.updated", admin);
        Assert.Equal((workflow, project), (updated.WorkflowId, updated.ProjectId));
        var drafts = rows.Where(r => r.EventType == "workflows.version.draft-saved").ToList();
        Assert.Equal(2, drafts.Count);
        Assert.Contains(drafts, r => r.WorkflowVersionId == v1 && r.WorkflowId == workflow);
        Assert.Contains(drafts, r => r.WorkflowVersionId == v2);

        var promoted = rows.Where(r => r.EventType == "workflows.version.promoted" && r.Outcome == "Granted").ToList();
        Assert.Equal(3, promoted.Count);
        Assert.All(promoted, r => Assert.Equal((_checker, project, "Admin"), (r.UserId!.Value, r.ProjectId!.Value, r.PersonaAtTime)));
        Assert.Contains(promoted, r => r.WorkflowVersionId == v1 && r.Attributes.Contains("\"environment\":\"Prod\"", StringComparison.Ordinal));
        var refused = One(rows, "workflows.version.promoted", admin, "Denied");
        Assert.Equal(v1, refused.WorkflowVersionId);
        Assert.False(string.IsNullOrEmpty(refused.ReasonCode));

        var rolledBack = One(rows, "workflows.workflow.rolled-back", _checker);
        Assert.Equal((workflow, project), (rolledBack.WorkflowId, rolledBack.ProjectId));
        HasAttribute(rolledBack, "environment", "Dev");
        var restored = One(rows, "workflows.version.restored", admin);
        Assert.Equal((workflow, v1), (restored.WorkflowId, restored.WorkflowVersionId));

        var triggerCreated = One(rows, "triggers.trigger.created", admin);
        HasAttribute(triggerCreated, "triggerId", triggerId);
        Assert.DoesNotContain(secret, triggerCreated.AllText, StringComparison.Ordinal);
        var toggles = rows.Where(r => r.EventType is "triggers.trigger.enabled" or "triggers.trigger.disabled").OrderBy(r => r.EventType == "triggers.trigger.enabled" ? 1 : 0).ToList();
        Assert.Equal(2, toggles.Count);
        Assert.Equal(new[] { "triggers.trigger.disabled", "triggers.trigger.enabled" }, toggles.Select(r => r.EventType).ToArray());
        Assert.All(toggles, r => HasAttribute(r, "triggerId", triggerId));

        var fired = Assert.Single(rows, r => r.EventType == "workflows.trigger.webhook-fired" && r.Outcome == "Granted");
        Assert.Equal(("Anonymous", (Guid?)_t.TenantId, (Guid?)workflow), (fired.PrincipalType, fired.TenantId, fired.WorkflowId));
        HasAttribute(fired, "triggerId", triggerId);
        var firedDenied = Assert.Single(rows, r => r.EventType == "workflows.trigger.webhook-fired" && r.Outcome == "Denied");
        Assert.Null(firedDenied.TenantId);
        Assert.DoesNotContain(secret, string.Join("|", rows.Select(r => r.AllText)), StringComparison.Ordinal);

        var deleted = One(rows, "workflows.workflow.deleted", admin);
        Assert.Equal((doomed, project), (deleted.WorkflowId, deleted.ProjectId));
    }

    /// <summary>Workflow Studio chat sessions: create, share and revoke each write one Granted row with the session and user ids, never the title.</summary>
    [Fact]
    public async Task ChatSessions_CreateShareRevoke_WriteOneGrantedRowEach()
    {
        var marker = Marker();
        var admin = _t.Users["Admin"];
        var project = await AuditFlows.InsertProjectAsync(_t);
        var member = _t.Users["Author"];
        await AuditFlows.AddMemberAsync(_t, project, member);
        using var client = await ClientAsync("Admin", marker);
        using var created = await client.PostAsJsonAsync("/api/v1/workflow-studio/sessions", new { projectId = project, workflowId = (Guid?)null, title = "Chat of alice@example.com" });
        await AuditFlows.ExpectAsync(HttpStatusCode.Created, created, "create chat session");
        var session = (await AuditFlows.JsonAsync(created)).GetProperty("sessionId").GetGuid();
        using var shared = await client.PostAsJsonAsync($"/api/v1/workflow-studio/sessions/{session}/share", new { userId = member });
        Assert.True(shared.IsSuccessStatusCode, "share: " + (int)shared.StatusCode + " " + await shared.Content.ReadAsStringAsync());
        using var revoked = await client.DeleteAsync($"/api/v1/workflow-studio/sessions/{session}/share/{member}");
        Assert.True(revoked.IsSuccessStatusCode, "revoke: " + (int)revoked.StatusCode);

        var rows = await RowsAsync(marker, "workflows.chat-session.created", "workflows.chat-session.shared", "workflows.chat-session.share-revoked");
        var c = One(rows, "workflows.chat-session.created", admin);
        HasAttribute(c, "sessionId", session);
        Assert.Equal(project, c.ProjectId);
        var s = One(rows, "workflows.chat-session.shared", admin);
        HasAttribute(s, "sessionId", session);
        HasAttribute(s, "userId", member);
        var r = One(rows, "workflows.chat-session.share-revoked", admin);
        HasAttribute(r, "userId", member);
        Assert.All(rows, x => Assert.DoesNotContain("alice@example.com", x.AllText, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Runs: start, cancel and run again each write one Granted row with the run ids (and the new run id).</summary>
    [Fact]
    public async Task Runs_StartCancelRerun_WriteOneGrantedRowEach()
    {
        var marker = Marker();
        var admin = _t.Users["Admin"];
        var project = await AuditFlows.InsertProjectAsync(_t);
        using var maker = await ClientAsync("Admin", marker);
        using var checker = await CheckerAsync(marker);
        var (workflow, _) = await AuditFlows.PromotedWorkflowAsync(maker, checker, project);

        AuditFlows.FreshKey(maker);
        using var started = await maker.PostAsJsonAsync("/api/v1/runs", new StartRunHttpRequest(workflow.ToString(), "{\"invoice\":42}"));
        await AuditFlows.ExpectAsync(HttpStatusCode.Accepted, started, "start run");
        var run = Guid.Parse((await AuditFlows.JsonAsync(started)).GetProperty("runId").GetString()!);
        AuditFlows.FreshKey(maker);
        await AuditFlows.ExpectAsync(HttpStatusCode.Accepted, await maker.PostAsJsonAsync($"/api/v1/runs/{run}/cancel", new { reason = (string?)null }), "cancel run");
        AuditFlows.FreshKey(maker);
        using var again = await maker.PostAsync($"/api/v1/runs/{run}/rerun", null);
        await AuditFlows.ExpectAsync(HttpStatusCode.Accepted, again, "rerun");
        var newRun = Guid.Parse((await AuditFlows.JsonAsync(again)).GetProperty("runId").GetString()!);

        var rows = await RowsAsync(marker, "runs.run.started", "runs.run.cancelled", "runs.run.rerun");
        var s = One(rows, "runs.run.started", admin);
        Assert.Equal((run, workflow, project), (s.RunId!.Value, s.WorkflowId!.Value, s.ProjectId!.Value));
        var c = One(rows, "runs.run.cancelled", admin);
        Assert.Equal(run, c.RunId);
        var r = One(rows, "runs.run.rerun", admin);
        Assert.Equal(run, r.RunId);
        HasAttribute(r, "newRunId", newRun);
        Assert.All(rows, x => Assert.DoesNotContain("invoice", x.AllText, StringComparison.Ordinal));
    }

    /// <summary>Queues: create, add item and re-queue each write one Granted row with the queue and item ids.</summary>
    [Fact]
    public async Task Queues_CreateAddRequeue_WriteOneGrantedRowEach()
    {
        var marker = Marker();
        var admin = _t.Users["Admin"];
        using var client = await ClientAsync("Admin", marker);
        using var created = await client.PostAsJsonAsync("/api/v1/queues", new { name = "audit-q-" + Guid.NewGuid().ToString("N")[..10], maxRetries = 3, projectId = (Guid?)null });
        await AuditFlows.ExpectAsync(HttpStatusCode.Created, created, "create queue");
        var queue = (await AuditFlows.JsonAsync(created)).GetProperty("queueId").GetGuid();
        using var added = await client.PostAsJsonAsync($"/api/v1/queues/{queue}/items", new { specificContentJson = "{\"apiKey\":\"sk-proj-" + new string('k', 40) + "\"}", reference = (string?)null, priority = 0, dueDate = (DateTime?)null });
        await AuditFlows.ExpectAsync(HttpStatusCode.Created, added, "add item");
        var item = (await AuditFlows.JsonAsync(added)).GetProperty("itemId").GetGuid();
        await AuditFlows.ExecAsync("UPDATE queues.QueueItems SET StatusId = 4, RetryCount = 3, EndedAt = SYSUTCDATETIME(), ExceptionMessage = 'boom' WHERE ItemId = @I;", ("@I", item));
        await AuditFlows.ExpectAsync(HttpStatusCode.NoContent, await client.PostAsync($"/api/v1/queues/{queue}/items/{item}/requeue", null), "requeue");

        var rows = await RowsAsync(marker, "queues.queue.created", "queues.item.added", "queues.item.requeued");
        HasAttribute(One(rows, "queues.queue.created", admin), "queueId", queue);
        var a = One(rows, "queues.item.added", admin);
        HasAttribute(a, "queueId", queue);
        HasAttribute(a, "itemId", item);
        var q = One(rows, "queues.item.requeued", admin);
        HasAttribute(q, "itemId", item);
        Assert.All(rows, x => Assert.DoesNotContain("sk-proj-", x.AllText, StringComparison.Ordinal));
    }

    /// <summary>Catalog: agent create, publish and archive; connector definition version publish (with the author's maker-checker refusal); connection
    /// create and archive. Each writes one Granted row with its declared id.</summary>
    [Fact]
    public async Task Catalog_AgentDefinitionConnection_WriteOneGrantedRowEach()
    {
        var marker = Marker();
        var admin = _t.Users["Admin"];
        using var maker = await ClientAsync("Admin", marker);
        using var checker = await CheckerAsync(marker);

        using var agent = await maker.PostAsJsonAsync("/api/v1/agents", new { name = FixedTestData.UniqueName("agent"), description = "d" });
        await AuditFlows.ExpectAsync(HttpStatusCode.Created, agent, "create agent");
        var agentId = (await AuditFlows.JsonAsync(agent)).GetProperty("agentId").GetGuid();
        using var draft = await maker.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", new { systemInstructions = "You help.", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000, toolVersionIds = Array.Empty<Guid>() });
        await AuditFlows.ExpectAsync(HttpStatusCode.OK, draft, "agent draft");
        var agentVersion = (await AuditFlows.JsonAsync(draft)).GetProperty("agentVersionId").GetGuid();
        await AuditFlows.ExpectAsync(HttpStatusCode.NoContent, await maker.SendAsync(await WithEtagAsync(maker, $"/api/v1/agents/versions/{agentVersion}", $"/api/v1/agents/versions/{agentVersion}/publish")), "publish agent");
        await AuditFlows.ExpectAsync(HttpStatusCode.OK, await maker.PatchAsJsonAsync($"/api/v1/agents/{agentId}", new { name = FixedTestData.UniqueName("renamed") }), "update agent");
        await AuditFlows.ExpectAsync(HttpStatusCode.NoContent, await maker.PostAsync($"/api/v1/agents/{agentId}/archive", null), "archive agent");

        using var definition = await maker.PostAsJsonAsync("/api/v1/connector-definitions", new { key = FixedTestData.UniqueName("k"), engine = "HttpApi", provider = "generic", displayName = "sk-proj-" + new string('d', 40), description = "d", iconKey = "http", manifest = JsonDocument.Parse(Manifest()).RootElement });
        await AuditFlows.ExpectAsync(HttpStatusCode.Created, definition, "create definition");
        var definitionBody = await AuditFlows.JsonAsync(definition);
        var definitionId = definitionBody.GetProperty("definitionId").GetGuid();
        var definitionVersion = definitionBody.GetProperty("definitionVersionId").GetGuid();
        using (var own = await maker.SendAsync(await WithEtagAsync(maker, $"/api/v1/connector-definitions/versions/{definitionVersion}", $"/api/v1/connector-definitions/versions/{definitionVersion}/publish")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, own.StatusCode);
        }

        await AuditFlows.ExpectAsync(HttpStatusCode.NoContent, await checker.SendAsync(await WithEtagAsync(checker, $"/api/v1/connector-definitions/versions/{definitionVersion}", $"/api/v1/connector-definitions/versions/{definitionVersion}/publish")), "publish definition");

        using var connection = await maker.PostAsJsonAsync("/api/v1/connections", new { definitionId, name = FixedTestData.UniqueName("c"), description = "d", baseUrl = $"https://{AllowedHost}/v1", parameters = new { region = "eu" } });
        await AuditFlows.ExpectAsync(HttpStatusCode.Created, connection, "create connection");
        var connectionId = (await AuditFlows.JsonAsync(connection)).GetProperty("connectionId").GetGuid();
        using var archived = await maker.PostAsync($"/api/v1/connections/{connectionId}/archive", null);
        Assert.True(archived.IsSuccessStatusCode, "archive connection: " + (int)archived.StatusCode + " " + await archived.Content.ReadAsStringAsync());

        var rows = await RowsAsync(marker, "catalog.agent.created", "catalog.agent.published", "catalog.agent.archived", "catalog.agent.updated", "catalog.connector-definition.version-published", "catalog.connection.created", "catalog.connection.archived");
        HasAttribute(One(rows, "catalog.agent.updated", admin), "agentId", agentId);
        HasAttribute(One(rows, "catalog.agent.created", admin), "agentId", agentId);
        HasAttribute(One(rows, "catalog.agent.published", admin), "agentVersionId", agentVersion);
        HasAttribute(One(rows, "catalog.agent.archived", admin), "agentId", agentId);
        HasAttribute(One(rows, "catalog.connector-definition.version-published", _checker), "definitionVersionId", definitionVersion);
        var refused = One(rows, "catalog.connector-definition.version-published", admin, "Denied");
        Assert.Equal("MAKER_CHECKER", refused.ReasonCode);
        var c = One(rows, "catalog.connection.created", admin);
        HasAttribute(c, "connectionId", connectionId);
        HasAttribute(c, "variant", "legacy");
        HasAttribute(One(rows, "catalog.connection.archived", admin), "connectionId", connectionId);
        Assert.All(rows, x => Assert.DoesNotContain("sk-proj-", x.AllText, StringComparison.Ordinal));
    }

    /// <summary>LLM: route create, update and delete; settings; tenant and project key views; project key set and delete. One Granted row each, never a key.</summary>
    [Fact]
    public async Task Llm_RoutesSettingsAndKeys_WriteOneGrantedRowEach()
    {
        var marker = Marker();
        var admin = _t.Users["Admin"];
        var project = await AuditFlows.InsertProjectAsync(_t);
        using var client = await ClientAsync("Admin", marker);
        var chain = new[] { new { providerId = "anthropic", modelId = "model-one", contextWindowTokens = 200000, inputPricePer1KUsd = 0.003m, outputPricePer1KUsd = 0.015m, enabled = true } };
        var routeKey = FixedTestData.UniqueName("audit");
        using (var created = await client.PostAsJsonAsync("/api/v1/llm/routes", new { routeKind = "Alias", routeKey, chain }))
        {
            Assert.True(created.IsSuccessStatusCode, "create route: " + (int)created.StatusCode + " " + await created.Content.ReadAsStringAsync());
        }

        using (var replaced = await client.PutAsJsonAsync($"/api/v1/llm/routes/Alias/{routeKey}", new { chain }))
        {
            Assert.True(replaced.IsSuccessStatusCode, "update route: " + (int)replaced.StatusCode);
        }

        await AuditFlows.ExpectAsync(HttpStatusCode.NoContent, await client.DeleteAsync($"/api/v1/llm/routes/Alias/{routeKey}"), "delete route");
        using (var settings = await client.PutAsJsonAsync("/api/v1/llm/settings", new { requireProjectKeys = false }))
        {
            Assert.True(settings.IsSuccessStatusCode, "settings: " + (int)settings.StatusCode);
        }

        await AuditFlows.ExpectAsync(HttpStatusCode.OK, await client.GetAsync("/api/v1/llm/provider-keys"), "view tenant keys");
        await AuditFlows.ExpectAsync(HttpStatusCode.OK, await client.GetAsync($"/api/v1/projects/{project}/llm/provider-keys"), "view project keys");
        var key = "sk-ant-" + new string('p', 48);
        await AuditFlows.ExpectAsync(HttpStatusCode.OK, await client.PutAsJsonAsync($"/api/v1/projects/{project}/llm/provider-keys/anthropic", new { apiKey = key }), "set project key");
        await AuditFlows.ExpectAsync(HttpStatusCode.NoContent, await client.DeleteAsync($"/api/v1/projects/{project}/llm/provider-keys/anthropic"), "delete project key");

        var rows = await RowsAsync(marker, "llm.route.created", "llm.route.updated", "llm.route.deleted", "llm.settings.updated", "llm.provider-key.viewed", "llm.project-key.viewed", "llm.project-key.set", "llm.project-key.deleted");
        HasAttribute(One(rows, "llm.route.created", admin), "routeKind", "Alias");
        var u = One(rows, "llm.route.updated", admin);
        HasAttribute(u, "routeKey", routeKey);
        HasAttribute(One(rows, "llm.route.deleted", admin), "routeKey", routeKey);
        One(rows, "llm.settings.updated", admin);
        One(rows, "llm.provider-key.viewed", admin);
        Assert.Equal(project, One(rows, "llm.project-key.viewed", admin).ProjectId);
        var set = One(rows, "llm.project-key.set", admin);
        Assert.Equal(project, set.ProjectId);
        HasAttribute(set, "providerId", "anthropic");
        var del = One(rows, "llm.project-key.deleted", admin);
        HasAttribute(del, "providerId", "anthropic");
        Assert.All(rows, x => Assert.DoesNotContain(new string('p', 20), x.AllText, StringComparison.Ordinal));
    }

    /// <summary>Secret health view and artifact settings update write one Granted row each.</summary>
    [Fact]
    public async Task SecretHealthAndArtifactSettings_WriteOneGrantedRowEach()
    {
        var marker = Marker();
        var admin = _t.Users["Admin"];
        using var client = await ClientAsync("Admin", marker);
        await AuditFlows.ExpectAsync(HttpStatusCode.OK, await client.GetAsync("/api/v1/admin/secret-health"), "secret health");
        await AuditFlows.ExpectAsync(HttpStatusCode.NoContent, await client.PutAsJsonAsync("/api/v1/artifacts/settings", new ArtifactSettingsHttpDto(30)), "artifact settings");

        var rows = await RowsAsync(marker, "secrets.health.viewed", "artifacts.settings.updated");
        One(rows, "secrets.health.viewed", admin);
        One(rows, "artifacts.settings.updated", admin);
    }

    /// <summary>Reads a version's ETag and builds the publish request carrying it as If-Match.</summary>
    private static async Task<HttpRequestMessage> WithEtagAsync(HttpClient client, string readUrl, string publishUrl)
    {
        var read = await client.GetAsync(readUrl);
        var request = new HttpRequestMessage(HttpMethod.Post, publishUrl);
        request.Headers.TryAddWithoutValidation("If-Match", read.Headers.ETag?.Tag ?? "\"0000000000000000\"");
        return request;
    }

    /// <summary>A minimal valid HttpApi connector manifest (as ConnectorFrameworkHttpTests uses).</summary>
    private static string Manifest() => JsonSerializer.Serialize(new
    {
        manifestVersion = 1, engine = "HttpApi", provider = "generic", version = "1.0.0",
        display = new { name = "Users", description = "Reads users.", iconKey = "http" },
        auth = new { type = "none" },
        connectionParameters = new { type = "object", properties = new { region = new { type = "string", @enum = new[] { "eu", "us" } } }, additionalProperties = false },
        operations = new[] { new { key = "get_user", displayName = "Get user", category = "Users", description = "One user.", http = new { method = "GET", path = "/users/{id}", recordsPath = "" }, parameters = new[] { new { name = "id", @in = "path", type = "string", required = true } } } },
    });
}
