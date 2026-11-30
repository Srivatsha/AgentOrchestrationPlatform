// File: RunReadabilityIntegrationTests.cs
// build-run-readability (phase A): the paged steps route and both full-payload routes through the real Gateway
// host, with the REAL RunStepsService, REAL RunSecretMaskerFactory and SqlSecretAssetNameReader over real
// assets.Assets rows, the REAL redactor and URL query remover, and the REAL SqlRunLedgerReader over
// observability.CostLedger. Only the engine history (IRunTraceSource) is scripted, because a finished
// orchestration needs a live worker.
//
// Cases: the paged shape and ledger totals; one identical 404 for another tenant's run, an unknown run, a malformed
// run id, a run in a project the caller is not a member of (and a member gets 200), an unknown node, visit, tool call
// index and part; 400 for bad paging and filters; a secret asset value masked in the paged route and BOTH payload
// routes (and in the issue text); and a payload over 16,000 characters cut in the paged route but returned whole
// (no 8,000 or 16,000 cut) by the payload route.
// Queue step 16: the tests work in the fixed Test Main tenant (shared, parallel) with Acme Corp as the foreign tenant (only its Admin calls the routes; nothing is written there): every project, workflow
// and asset name is unique to the test and carries the "tst-" prefix, the secret asset of the masking test removes itself, and each assertion reads the test's own run by id.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.LlmGateway.Domain;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Run readability routes over the real host and real SQL Server.</summary>
public sealed class RunReadabilityIntegrationTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private const string Secret = "tok-SECRET-5521-qW";
    private const string Marker = "[secret withheld]";
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;
    private Guid _tenantId;
    private Guid _userId;
    private Guid _otherTenantId;
    private Guid _otherUserId;

    /// <summary>Scripted engine history.</summary>
    private sealed class ScriptedTrace : IRunTraceSource
    {
        /// <summary>The history JSON returned for every run.</summary>
        public string? History { get; set; }

        /// <inheritdoc />
        public Task<RunTrace> GetTraceAsync(RunId runId, CancellationToken cancellationToken = default) => Task.FromResult(new RunTrace(History, null));
    }

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public RunReadabilityIntegrationTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Uses the fixed Test Main tenant and its Admin, and Acme Corp (read through its Admin only) as the foreign tenant.</summary>
    public async Task InitializeAsync()
    {
        (_tenantId, _userId) = await TestSupport.CreateTestTenantAsync();
        (_otherTenantId, _otherUserId) = await TestSupport.CreateOtherTenantAsync();
    }

    /// <summary>Nothing to clean up: the rows are unique to each test and carry the "tst-" prefix; the secret asset of the masking test removes itself.</summary>
    public Task DisposeAsync() => Task.CompletedTask;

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

    /// <summary>Seeds a workflow (optionally in a project) with a Running run for the tenant.</summary>
    private async Task<Guid> SeedRunAsync(Guid? projectId = null)
    {
        Guid workflowId = Guid.NewGuid(), versionId = Guid.NewGuid(), runId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
            VALUES (@W, @T, @N, 'run readability test', @U, SYSUTCDATETIME(), @P);
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@R, @T, @V, NULL, 'Running', @Rs, SYSUTCDATETIME(), NULL);",
            ("@W", workflowId), ("@T", _tenantId), ("@N", FixedTestData.UniqueName("readability")), ("@U", _userId), ("@V", versionId), ("@R", runId), ("@Rs", runId.ToString()), ("@P", projectId));
        return runId;
    }

    private static Task SeedAssetAsync(Guid tenantId, string name, string value) =>
        ExecAsync(
            "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, TextValue, IsSecret, CreatedAt, UpdatedAt) VALUES (NEWID(), @T, NULL, @N, 1, @V, 1, SYSUTCDATETIME(), SYSUTCDATETIME());",
            ("@T", tenantId), ("@N", name), ("@V", value));

    private static Task LedgerAsync(Guid runId, Guid tenantId, string nodeId, DateTime recordedAtUtc, int prompt, int completion, decimal cost) =>
        ExecAsync(@"
            INSERT INTO observability.CostLedger (CostLedgerId, RunId, TenantId, Provider, Model, PromptTokens, CompletionTokens, CostUsd, NodeKey, RecordedAt)
            VALUES (NEWID(), @R, @T, 'anthropic', 'm', @P, @C, @U, @K, @At);",
            ("@R", runId), ("@T", tenantId), ("@P", prompt), ("@C", completion), ("@U", cost), ("@K", NodeKey.FromNodeId(nodeId)), ("@At", recordedAtUtc));

    private async Task<HttpClient> ClientAsync(string? history, Guid? userId = null, Guid? tenantId = null)
    {
        var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var trace = new ScriptedTrace { History = history };
            services.AddScoped<IRunTraceSource>(_ => trace);
        }));
        return await TokenClientAsync(host, userId ?? _userId, tenantId ?? _tenantId);
    }

    private static async Task<HttpClient> TokenClientAsync(WebApplicationFactory<Program> host, Guid userId, Guid tenantId)
    {
        var client = host.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(userId, tenantId));
        response.EnsureSuccessStatusCode();
        var token = (await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    // ------------------------------------------------------------------ history builders

    private static string LookupScheduled() => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["EventType"] = 4, ["EventId"] = 0, ["Timestamp"] = "2026-11-10T09:59:59Z",
        ["Name"] = "AgentPlatform.AgentRunner.Infrastructure.Orchestration.ResolveAssetsActivity", ["Input"] = "[{}]",
    });

    private static string LookupCompleted(string assetName, string textValue) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["EventType"] = 5, ["TaskScheduledId"] = 0, ["Timestamp"] = "2026-11-10T09:59:59Z",
        ["Result"] = "{\"Assets\":{" + JsonSerializer.Serialize(assetName) + ":{\"Kind\":0,\"ValueJson\":" + JsonSerializer.Serialize(JsonSerializer.Serialize(textValue)) + ",\"IsSecret\":true}}}",
    });

    private static string NodeScheduled(string nodeId, int eventId, string at, string nodeType, Dictionary<string, string>? props = null, string? previous = null, int visit = 1)
    {
        var properties = new Dictionary<string, object> { ["$type"] = "System.Collections.ObjectModel.ReadOnlyDictionary`2[[System.String],[System.String]]" };
        foreach (var (k, v) in props ?? new Dictionary<string, string>())
        {
            properties[k] = v;
        }

        var context = new Dictionary<string, object?>
        {
            ["NodeId"] = nodeId, ["NodeType"] = nodeType, ["Properties"] = properties, ["NodeVisitCount"] = visit,
            ["PreviousOutputPayloadJson"] = previous, ["ExternalEventPayloadJson"] = null,
        };
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["EventType"] = 4, ["Name"] = "AgentPlatform.AgentRunner.Infrastructure.Orchestration.NodeExecutionActivity", ["EventId"] = eventId,
            ["Timestamp"] = at, ["Input"] = JsonSerializer.Serialize(new object[] { context }),
        });
    }

    private static string NodeDone(int scheduledId, string at, string? output, int status = 0, string? error = null) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["EventType"] = 5, ["TaskScheduledId"] = scheduledId, ["Timestamp"] = at,
        ["Result"] = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["NodeId"] = "x", ["Status"] = status, ["OutputPayloadJson"] = output, ["OutputSummary"] = null,
            ["ErrorCategory"] = status == 1 ? 1 : null, ["ErrorMessage"] = error, ["ExternalEventName"] = null,
        }),
    });

    private static string History(params string[] events) => "[" + string.Join(",", events) + "]";

    private static string AgentOutput(params (string Tool, string Outcome, string Args, string Result)[] calls) => JsonSerializer.Serialize(new
    {
        agentId = "a-1", agentVersionId = "av-1", agentName = "Navigator", versionNumber = 1, turnText = "done", iterationsUsed = 2,
        toolCallCount = calls.Length, refusedToolCalls = calls.Count(c => c.Outcome == "refused"),
        toolCalls = calls.Select((c, i) => new { iteration = i + 1, toolName = c.Tool, arguments = c.Args, outcome = c.Outcome, result = c.Result }).ToArray(),
    });

    private static async Task<(HttpStatusCode Status, string Body)> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static string ProblemKey(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        return $"{root.GetProperty("status")}|{root.GetProperty("title")}|{(root.TryGetProperty("detail", out var d) ? d.ToString() : string.Empty)}|{root.GetProperty("type")}";
    }

    private static string SimpleHistory() => History(
        NodeScheduled("agent1", 1, "2026-11-03T10:00:00Z", "agent.invoke"),
        NodeDone(1, "2026-11-03T10:00:09Z", AgentOutput(("search", "succeeded", "{\"q\":\"x\"}", "{\"hits\":3}"), ("open_page", "refused", "{}", "{\"error\":{\"code\":\"HOST_NOT_ALLOWED\"}}"))),
        NodeScheduled("call", 2, "2026-11-03T10:00:10Z", "toolkit.http"),
        NodeDone(2, "2026-11-03T10:00:11Z", "{\"ok\":true}"));

    // ------------------------------------------------------------------ tests

    /// <summary>The paged route returns steps, issues, totals from the real ledger and the agent's tool calls.</summary>
    [Fact]
    public async Task Steps_ReturnsTheShape_WithLedgerTotals()
    {
        var runId = await SeedRunAsync();
        await LedgerAsync(runId, _tenantId, "agent1", new DateTime(2026, 11, 3, 10, 0, 5, DateTimeKind.Utc), 100, 20, 0.012m);
        await LedgerAsync(runId, _tenantId, "agent1", new DateTime(2026, 11, 3, 10, 0, 6, DateTimeKind.Utc), 50, 10, 0.003m);
        using var client = await ClientAsync(SimpleHistory());

        var (status, body) = await GetAsync(client, $"/api/v1/runs/{runId}/steps?pageSize=10");
        Assert.True(status == HttpStatusCode.OK, body);
        var page = JsonSerializer.Deserialize<RunStepsPageHttpResponse>(body, Web)!;

        Assert.False(page.IsTerminal);
        Assert.Equal(2, page.TotalCount);
        Assert.Equal(new[] { "call", "agent1" }, page.Items.Select(i => i.NodeId));
        Assert.Equal(2, page.Totals.ModelCalls);
        Assert.Equal(0.015m, page.Totals.CostUsd);
        Assert.Equal(1, page.Totals.AgentSteps);
        var agent = page.Items[1];
        Assert.Equal(2, agent.Model!.Calls);
        Assert.Equal(150, agent.Model.PromptTokens);
        Assert.Equal(new[] { 1, 0 }, agent.Agent!.ToolCalls.Select(c => c.Index));
        Assert.Equal("HOST_NOT_ALLOWED", agent.Agent.ToolCalls[0].ErrorCode);
        Assert.Contains(page.Issues, i => i.Code == "HOST_NOT_ALLOWED" && i.Severity == "Error");
        Assert.Contains("\"hasProblems\":true", body);
    }

    /// <summary>Another tenant's run, a missing run, a malformed id, an unreachable project run and every unknown step, visit, call and part return one identical 404 on all three routes; a project member gets 200.</summary>
    [Fact]
    public async Task UnknownForeignAndUnreachable_ReturnTheSame404_OnAllRoutes()
    {
        var runId = await SeedRunAsync();

        var projectId = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", projectId), ("@T", _tenantId), ("@N", FixedTestData.UniqueName("p")), ("@U", _userId));
        var hiddenRun = await SeedRunAsync(projectId);
        var author = await TestSupport.CreateUserWithPersonaAsync(_tenantId, "Author");

        var history = SimpleHistory();
        using var owner = await ClientAsync(history);
        using var foreigner = await ClientAsync(history, _otherUserId, _otherTenantId);
        using var nonMember = await ClientAsync(history, author);

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(owner, $"/api/v1/runs/{runId}/steps")).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(owner, $"/api/v1/runs/{runId}/steps/call/payload?part=output")).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(owner, $"/api/v1/runs/{runId}/steps/agent1/tool-calls/0/payload?part=result")).Status);

        var cases = new (HttpClient Client, string Path)[]
        {
            (foreigner, $"/api/v1/runs/{runId}/steps"),
            (foreigner, $"/api/v1/runs/{runId}/steps/call/payload?part=output"),
            (foreigner, $"/api/v1/runs/{runId}/steps/agent1/tool-calls/0/payload?part=result"),
            (owner, $"/api/v1/runs/{Guid.NewGuid()}/steps"),
            (owner, $"/api/v1/runs/{Guid.NewGuid()}/steps/call/payload?part=output"),
            (owner, "/api/v1/runs/not-a-guid/steps"),
            (owner, "/api/v1/runs/not-a-guid/steps/call/tool-calls/0/payload?part=result"),
            (nonMember, $"/api/v1/runs/{hiddenRun}/steps"),
            (nonMember, $"/api/v1/runs/{hiddenRun}/steps/call/payload?part=output"),
            (nonMember, $"/api/v1/runs/{hiddenRun}/steps/agent1/tool-calls/0/payload?part=result"),
            (owner, $"/api/v1/runs/{runId}/steps/missing/payload?part=output"),
            (owner, $"/api/v1/runs/{runId}/steps/call/payload?part=output&visit=2"),
            (owner, $"/api/v1/runs/{runId}/steps/call/payload?part=bogus"),
            (owner, $"/api/v1/runs/{runId}/steps/call/payload"),
            (owner, $"/api/v1/runs/{runId}/steps/agent1/tool-calls/9/payload?part=result"),
            (owner, $"/api/v1/runs/{runId}/steps/agent1/tool-calls/0/payload?part=bogus"),
            (owner, $"/api/v1/runs/{runId}/steps/agent1/tool-calls/0/payload?part=result&visit=3"),
            (owner, $"/api/v1/runs/{runId}/steps/call/tool-calls/0/payload?part=result"),
        };
        var bodies = new List<string>();
        foreach (var (client, path) in cases)
        {
            var (status, body) = await GetAsync(client, path);
            Assert.True(status == HttpStatusCode.NotFound, $"{path} returned {status}: {body}");
            bodies.Add(ProblemKey(body));
        }

        Assert.Single(bodies.Distinct());

        await ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = 'Author';",
            ("@P", projectId), ("@U", author), ("@T", _tenantId));
        using var member = await ClientAsync(history, author);
        var (memberStatus, memberBody) = await GetAsync(member, $"/api/v1/runs/{hiddenRun}/steps");
        Assert.True(memberStatus == HttpStatusCode.OK, memberBody);
    }

    /// <summary>Bad paging and filter values are 400 and say nothing about the run.</summary>
    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("outcome=nonsense")]
    [InlineData("kind=nonsense")]
    public async Task BadQuery_Is400(string query)
    {
        var runId = await SeedRunAsync();
        using var client = await ClientAsync(SimpleHistory());

        var (status, _) = await GetAsync(client, $"/api/v1/runs/{runId}/steps?{query}");
        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    /// <summary>The filters work through the route: problems only, and kind.</summary>
    [Fact]
    public async Task Filters_WorkThroughTheRoute()
    {
        var runId = await SeedRunAsync();
        using var client = await ClientAsync(SimpleHistory());

        var problems = JsonSerializer.Deserialize<RunStepsPageHttpResponse>((await GetAsync(client, $"/api/v1/runs/{runId}/steps?outcome=problems")).Body, Web)!;
        var tools = JsonSerializer.Deserialize<RunStepsPageHttpResponse>((await GetAsync(client, $"/api/v1/runs/{runId}/steps?kind=Tool")).Body, Web)!;

        Assert.Equal("agent1", Assert.Single(problems.Items).NodeId);
        Assert.Equal("call", Assert.Single(tools.Items).NodeId);
    }

    /// <summary>A secret asset value is masked in the paged route (input, output, tool calls, issues) and in both payload routes.</summary>
    [Fact]
    public async Task SecretValue_IsMasked_InThePagedRoute_AndBothPayloadRoutes()
    {
        var assetName = FixedTestData.UniqueName("apikey");
        await SeedAssetAsync(_tenantId, assetName, Secret);
        try
        {
            await SecretValueIsMaskedAsync(assetName);
        }
        finally
        {
            await ExecAsync("DELETE FROM assets.Assets WHERE TenantId = @T AND Name = @N;", ("@T", _tenantId), ("@N", assetName));
        }
    }

    /// <summary>The body of the masking test: the secret asset exists under <paramref name="assetName"/> while it runs.</summary>
    /// <param name="assetName">The unique name of the secret asset the test seeded.</param>
    /// <returns>A task that completes when every assertion has run.</returns>
    private async Task SecretValueIsMaskedAsync(string assetName)
    {
        var runId = await SeedRunAsync();
        var output = AgentOutput(
            ("login", "succeeded", $"{{\"password\":\"{Secret}\",\"note\":\"use {Secret} please\"}}", $"{{\"echo\":\"saw {Secret}\"}}"),
            ("open_page", "refused", "{}", $"{{\"error\":{{\"code\":\"BLOCKED\",\"message\":\"token {Secret} rejected\"}}}}"));
        var history = History(
            LookupScheduled(), LookupCompleted(assetName, Secret),
            NodeScheduled("agent1", 1, "2026-11-10T10:00:00Z", "agent.invoke", new Dictionary<string, string> { ["Key"] = Secret }, previous: $"{{\"up\":\"{Secret}\"}}"),
            NodeDone(1, "2026-11-10T10:00:05Z", output));
        using var client = await ClientAsync(history);

        var (_, paged) = await GetAsync(client, $"/api/v1/runs/{runId}/steps");
        var (_, input) = await GetAsync(client, $"/api/v1/runs/{runId}/steps/agent1/payload?part=input");
        var (_, stepOutput) = await GetAsync(client, $"/api/v1/runs/{runId}/steps/agent1/payload?part=output");
        var (_, args) = await GetAsync(client, $"/api/v1/runs/{runId}/steps/agent1/tool-calls/0/payload?part=arguments");
        var (_, result) = await GetAsync(client, $"/api/v1/runs/{runId}/steps/agent1/tool-calls/0/payload?part=result");
        var (_, refusedResult) = await GetAsync(client, $"/api/v1/runs/{runId}/steps/agent1/tool-calls/1/payload?part=result");

        foreach (var body in new[] { paged, input, stepOutput, args, result, refusedResult })
        {
            Assert.DoesNotContain(Secret, body);
        }

        Assert.Contains(Marker, input);
        Assert.Contains(Marker, stepOutput);
        Assert.Contains(Marker, args);
        Assert.Contains(Marker, result);
        Assert.Contains(Marker, refusedResult);
        Assert.Contains(Marker, paged);
        var item = JsonSerializer.Deserialize<RunStepsPageHttpResponse>(paged, Web)!.Items.Single();
        Assert.Equal(new[] { "Key" }, item.WithheldProperties);
    }

    /// <summary>A payload over 16,000 characters is cut in the paged route with a flag, and returned whole by the payload route (no 8,000 cut either).</summary>
    [Fact]
    public async Task LargePayload_IsCutInThePage_ButReturnedWholeByThePayloadRoute()
    {
        var runId = await SeedRunAsync();
        var big = "{\"text\":\"" + new string('x', 30_000) + "\"}";
        var history = History(NodeScheduled("n", 1, "2026-11-03T10:00:00Z", "toolkit.http"), NodeDone(1, "2026-11-03T10:00:01Z", big));
        using var client = await ClientAsync(history);

        var page = JsonSerializer.Deserialize<RunStepsPageHttpResponse>((await GetAsync(client, $"/api/v1/runs/{runId}/steps")).Body, Web)!;
        var full = JsonSerializer.Deserialize<RunPayloadHttpResponse>((await GetAsync(client, $"/api/v1/runs/{runId}/steps/n/payload?part=output")).Body, Web)!;

        var item = page.Items.Single();
        Assert.Equal(16_000, item.Output!.Length);
        Assert.True(item.OutputTruncated);
        Assert.Equal(big, full.Text);
        Assert.False(full.Withheld);
        Assert.Contains(page.Issues, i => i.Code == "OUTPUT_TOO_LARGE" && i.Action == "showFull");
    }
}
