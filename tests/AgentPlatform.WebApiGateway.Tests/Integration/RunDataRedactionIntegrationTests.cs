// File: RunDataRedactionIntegrationTests.cs
// Proves component-technical-specification.md section 22, "Redaction", through the real Gateway host:
// real JWT bearer validation and personas, the real controllers, the REAL RunPayloadRedactor over the
// REAL ObservabilityRunTextRedactionFilterAdapter wrapping the REAL shared DefaultRedactionFilter,
// the real redacting reader, run list store, timeline service, approval inbox and
// EfApprovalTaskListReader over the real SQL Server. Three seams are scripted because they sit outside
// this database: the engine's view of a run (IWorkflowRunDispatcher - a finished orchestration needs a
// live worker), the Approvals service's visible-task list (IApprovalTaskService - the real one is an
// HTTP service) and the engine history (IRunTraceSource). Rerun is exercised with no scripted seam.
//
// Each case asserts that no raw secret appears ANYWHERE in the response body, that the redacted fields
// are valid JSON where the stored value was, and that the stored rows still hold the original values.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Redaction of run data in Gateway responses, against the real host and real SQL Server.</summary>
public sealed class RunDataRedactionIntegrationTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private const string PasswordSecret = "Sup3r-Secret-Pw-9911";
    private const string ApiKeySecret = "key-ZZZ-0000-1111-2222";
    private const string TokenSecret = "tok3nvalue98765432";
    private const string Email = "jane.doe@example.com";

    private static readonly string[] AllSecrets = { PasswordSecret, ApiKeySecret, TokenSecret, Email };

    private static readonly string RawInput =
        "{\"customer\":\"" + Email + "\",\"password\":\"" + PasswordSecret + "\",\"nested\":{\"items\":[{\"apiKey\":\"" + ApiKeySecret + "\",\"qty\":3}],\"note\":\"call me, token=" + TokenSecret + "\"}}";

    private static readonly string RawOutput =
        "{\"FinalNodeId\":\"done\",\"Succeeded\":false,\"OutputSummary\":\"failed for " + Email + "\",\"clientSecret\":\"" + PasswordSecret + "\"," +
        "\"InlineSteps\":[{\"NodeId\":\"call\",\"NodeType\":\"toolkit.http\",\"Visit\":1,\"Succeeded\":false,\"StartedAt\":\"2026-11-03T10:00:01Z\",\"CompletedAt\":\"2026-11-03T10:00:02Z\"," +
        "\"Summary\":\"sent to " + Email + "\",\"ErrorCategory\":\"ToolFailure\",\"ErrorMessage\":\"401 using token=" + TokenSecret + "\"}]}";

    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;
    private Guid _tenantId;
    private Guid _userId;

    /// <summary>Scripted engine view of runs, keyed by run id.</summary>
    private sealed class ScriptedDispatcher : IWorkflowRunDispatcher
    {
        /// <summary>The status and output the engine reports for each run.</summary>
        public Dictionary<RunId, (RunStatus Status, string? Output)> Observed { get; } = new();

        /// <inheritdoc />
        public Task DispatchAsync(RunId runId, WorkflowVersionId workflowVersionId, string inputPayloadJson, CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public Task<(RunStatus? Status, string? OutputPayloadJson)> GetStatusAsync(RunId runId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Observed.TryGetValue(runId, out var o) ? ((RunStatus?)o.Status, o.Output) : (null, null));

        /// <inheritdoc />
        public Task<bool> TryRaiseCancelAsync(RunId runId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    /// <summary>Scripted list of the approval tasks the caller may see.</summary>
    private sealed class ScriptedApprovals : IApprovalTaskService
    {
        /// <summary>Visible pending ids.</summary>
        public List<Guid> Pending { get; } = new();

        /// <inheritdoc />
        public Task ResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment) => Task.CompletedTask;

        /// <inheritdoc />
        public Task<IReadOnlyList<Guid>> ListVisibleTaskIdsAsync(ApprovalListState state, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Guid>>(state == ApprovalListState.Pending ? Pending : Array.Empty<Guid>());

        /// <inheritdoc />
        public Task<ApprovalTaskIdPage> ListVisibleTaskIdsPageAsync(ApprovalListState state, int page, int pageSize, CancellationToken cancellationToken = default, ApprovalListFilterSpec? filter = null)
        {
            var all = state == ApprovalListState.Pending ? Pending : new List<Guid>();
            return Task.FromResult(new ApprovalTaskIdPage(all.Skip((page - 1) * pageSize).Take(pageSize).ToList(), all.Count));
        }
    }

    /// <summary>Scripted engine history.</summary>
    private sealed class ScriptedTrace : IRunTraceSource
    {
        /// <summary>The history JSON returned for every run.</summary>
        public string? History { get; set; }

        /// <inheritdoc />
        public Task<RunTrace> GetTraceAsync(RunId runId, CancellationToken cancellationToken = default) => Task.FromResult(new RunTrace(History, null));
    }

    /// <summary>Creates the test class over the shared real host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public RunDataRedactionIntegrationTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Uses the fixed Test Main tenant and its fixed Admin user.</summary>
    public async Task InitializeAsync()
    {
        (_tenantId, _userId) = await TestSupport.CreateTenantWithPersonaAsync("Admin");
    }

    /// <summary>Cancels the runs this class started through the Gateway (no worker serves the test host, so they would stay Running and count against the tenant's quota); rows are otherwise uniquely named or id-keyed inside the fixed tenant.</summary>
    /// <remarks>Steps: 1. Mark the open runs of the workflows this class promoted as Cancelled through <see cref="TestSupport.RunCleanup"/>.</remarks>
    public Task DisposeAsync() => _runCleanup.CancelAsync();

    /// <summary>Tracks the workflows this class starts runs of, so DisposeAsync can cancel them.</summary>
    private readonly TestSupport.RunCleanup _runCleanup = new();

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

    private static async Task<string?> ScalarStringAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? null : (string)result;
    }

    /// <summary>Seeds a workflow (graph with an approval node) and one version, returning their ids.</summary>
    private async Task<Guid> SeedVersionAsync()
    {
        var workflowId = _runCleanup.Track(Guid.NewGuid());
        var versionId = Guid.NewGuid();
        const string graph = "{\"StartNodeId\":\"gate\",\"Nodes\":[{\"NodeId\":\"gate\",\"NodeType\":\"approval.human\",\"DisplayName\":\"Sign-off\"}]}";
        await ExecAsync(@"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt)
            VALUES (@W, @T, @N, 'redaction test', @U, SYSUTCDATETIME());
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 1, @G, HASHBYTES('SHA2_256', @G), 'Draft', @U, SYSUTCDATETIME());",
            ("@W", workflowId), ("@T", _tenantId), ("@N", $"Redaction {workflowId:N}"), ("@U", _userId), ("@V", versionId), ("@G", graph));
        return versionId;
    }

    private async Task<Guid> SeedRunAsync(Guid versionId, string status, string? input)
    {
        var runId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@R, @T, @V, NULL, @S, @R_s, SYSUTCDATETIME(), NULL);
            IF @I IS NOT NULL INSERT INTO execution.RunInputs (RunId, InputPayloadJson) VALUES (@R, @I);",
            ("@R", runId), ("@R_s", runId.ToString()), ("@T", _tenantId), ("@V", versionId), ("@S", status), ("@I", input));
        return runId;
    }

    private async Task<HttpClient> ClientAsync(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient();
        var tokenResponse = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(_userId, _tenantId));
        tokenResponse.EnsureSuccessStatusCode();
        var token = (await tokenResponse.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client;
    }

    private WebApplicationFactory<Program> Host(ScriptedDispatcher dispatcher, ScriptedApprovals approvals, ScriptedTrace trace) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddScoped<IWorkflowRunDispatcher>(_ => dispatcher);
            services.AddScoped<IApprovalTaskService>(_ => approvals);
            services.AddScoped<IRunTraceSource>(_ => trace);
        }));

    private static void AssertNoSecrets(string body)
    {
        foreach (var secret in AllSecrets)
        {
            Assert.DoesNotContain(secret, body);
        }
    }

    private static void AssertRedactedInput(string? inputJson)
    {
        Assert.NotNull(inputJson);
        AssertNoSecrets(inputJson);
        using var doc = JsonDocument.Parse(inputJson);
        Assert.Equal("[REDACTED]", doc.RootElement.GetProperty("password").GetString());
        Assert.Equal("[REDACTED_EMAIL]", doc.RootElement.GetProperty("customer").GetString());
        var item = doc.RootElement.GetProperty("nested").GetProperty("items")[0];
        Assert.Equal("[REDACTED]", item.GetProperty("apiKey").GetString());
        Assert.Equal(3, item.GetProperty("qty").GetInt32());
        Assert.Contains("[REDACTED_SECRET]", doc.RootElement.GetProperty("nested").GetProperty("note").GetString());
    }

    private static void AssertRedactedOutput(string? outputJson)
    {
        Assert.NotNull(outputJson);
        AssertNoSecrets(outputJson);
        using var doc = JsonDocument.Parse(outputJson);
        Assert.Equal("[REDACTED]", doc.RootElement.GetProperty("clientSecret").GetString());
        Assert.Equal("failed for [REDACTED_EMAIL]", doc.RootElement.GetProperty("OutputSummary").GetString());
    }

    /// <summary>Run detail returns redacted input and output, and the stored rows keep the raw values.</summary>
    [Fact]
    public async Task RunDetail_ReturnsRedactedInputAndOutput_AndStoredDataIsUnchanged()
    {
        var versionId = await SeedVersionAsync();
        var runId = await SeedRunAsync(versionId, "Running", RawInput);
        var dispatcher = new ScriptedDispatcher();
        dispatcher.Observed[new RunId(runId)] = (RunStatus.Completed, RawOutput);
        using var client = await ClientAsync(Host(dispatcher, new ScriptedApprovals(), new ScriptedTrace()));

        var response = await client.GetAsync($"/api/v1/runs/{runId}");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertNoSecrets(body);
        var run = JsonSerializer.Deserialize<RunSummaryHttpResponse>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        AssertRedactedInput(run.InputPayloadJson);
        AssertRedactedOutput(run.OutputPayloadJson);

        // The reconcile on this read persisted the engine's raw output; the stored input is untouched too.
        Assert.Equal(RawOutput, await ScalarStringAsync("SELECT OutputPayloadJson FROM execution.RunOutputs WHERE RunId = @R;", ("@R", runId)));
        Assert.Equal(RawInput, await ScalarStringAsync("SELECT InputPayloadJson FROM execution.RunInputs WHERE RunId = @R;", ("@R", runId)));
    }

    /// <summary>The run list carries no raw secret in any row, and each row's fields stay valid.</summary>
    [Fact]
    public async Task RunList_RowsCarryNoRawSecrets()
    {
        var versionId = await SeedVersionAsync();
        var runId = await SeedRunAsync(versionId, "Running", RawInput);
        using var client = await ClientAsync(Host(new ScriptedDispatcher(), new ScriptedApprovals(), new ScriptedTrace()));

        var response = await client.GetAsync("/api/v1/runs?pageSize=200&status=Running");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(runId.ToString(), body, StringComparison.OrdinalIgnoreCase);
        AssertNoSecrets(body);
        var page = JsonSerializer.Deserialize<RunSummaryPageHttpResponse>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.All(page.Items.Where(r => r.InputPayloadJson is not null), r => JsonDocument.Parse(r.InputPayloadJson!));
    }

    /// <summary>The timeline's input, outcome summary and node summary and error message are redacted.</summary>
    [Fact]
    public async Task Timeline_RedactsInput_OutcomeSummary_AndNodeMessages()
    {
        var versionId = await SeedVersionAsync();
        var runId = await SeedRunAsync(versionId, "Running", RawInput);
        var dispatcher = new ScriptedDispatcher();
        dispatcher.Observed[new RunId(runId)] = (RunStatus.Completed, RawOutput);
        using var client = await ClientAsync(Host(dispatcher, new ScriptedApprovals(), new ScriptedTrace()));

        var response = await client.GetAsync($"/api/v1/runs/{runId}/timeline");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertNoSecrets(body);
        var timeline = JsonSerializer.Deserialize<RunTimelineHttpResponse>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        AssertRedactedInput(timeline.InputPayloadJson);
        Assert.Equal("failed for [REDACTED_EMAIL]", timeline.OutcomeSummary);
        var node = Assert.Single(timeline.Nodes, n => n.NodeId == "call");
        Assert.Equal("sent to [REDACTED_EMAIL]", node.Summary);
        Assert.Contains("[REDACTED_SECRET]", node.ErrorMessage);
    }

    /// <summary>Approval task detail redacts the run input and the preceding output, before shortening.</summary>
    [Fact]
    public async Task ApprovalDetail_RedactsRunInputAndPrecedingOutput()
    {
        var versionId = await SeedVersionAsync();
        var runId = await SeedRunAsync(versionId, "Running", RawInput);
        var taskId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, CreatedAt)
            VALUES (@Id, @R, 'gate', 'Pending', 'role:Approver', DATEADD(HOUR, 1, SYSUTCDATETIME()), SYSUTCDATETIME());",
            ("@Id", taskId), ("@R", runId));

        var preceding = "{\"token\":\"" + TokenSecret + "\",\"who\":\"" + Email + "\"}";
        var nodeJson = JsonSerializer.Serialize(new { NodeId = "gate", PreviousOutputPayloadJson = preceding });
        var history = JsonSerializer.Serialize(new[] { new { EventType = 4, Name = "NodeExecutionActivity", Input = JsonSerializer.Serialize(new[] { JsonDocument.Parse(nodeJson).RootElement }) } });
        var approvals = new ScriptedApprovals();
        approvals.Pending.Add(taskId);
        using var client = await ClientAsync(Host(new ScriptedDispatcher(), approvals, new ScriptedTrace { History = history }));

        var response = await client.GetAsync($"/api/v1/approvals/{taskId}");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertNoSecrets(body);
        var detail = JsonSerializer.Deserialize<ApprovalTaskDetailHttpResponse>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        AssertRedactedInput(detail.RunInputJson);
        using var precedingDoc = JsonDocument.Parse(detail.PrecedingOutputJson!);
        Assert.Equal("[REDACTED]", precedingDoc.RootElement.GetProperty("token").GetString());
        Assert.Equal("[REDACTED_EMAIL]", precedingDoc.RootElement.GetProperty("who").GetString());
    }

    /// <summary>A secret that straddles the 8,000-character display limit never reaches the response, partly or whole.</summary>
    [Fact]
    public async Task ApprovalDetail_SecretStraddlingTheLimit_NeverEscapes()
    {
        const string secret = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        // "token=" ends at index 7996, so the first four secret characters sit before the 8,000 cut.
        var input = new string('x', 7989) + " token=" + secret + " tail";
        var versionId = await SeedVersionAsync();
        var runId = await SeedRunAsync(versionId, "Running", input);
        var taskId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, CreatedAt)
            VALUES (@Id, @R, 'gate', 'Pending', 'role:Approver', DATEADD(HOUR, 1, SYSUTCDATETIME()), SYSUTCDATETIME());",
            ("@Id", taskId), ("@R", runId));
        var approvals = new ScriptedApprovals();
        approvals.Pending.Add(taskId);
        using var client = await ClientAsync(Host(new ScriptedDispatcher(), approvals, new ScriptedTrace()));

        var response = await client.GetAsync($"/api/v1/approvals/{taskId}");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("ABCD", body);
        Assert.DoesNotContain(secret, body);
    }

    /// <summary>A rerun starts from the original stored input (secrets intact), while the new run's own response is redacted.</summary>
    [Fact]
    public async Task Rerun_UsesTheOriginalStoredInput_AndTheNewRunsResponseIsRedacted()
    {
        var workflowId = await SeedAndPromoteWorkflowAsync();
        using var client = await ClientAsync(_factory);

        var start = await client.PostAsJsonAsync("/api/v1/runs", new StartRunHttpRequest(workflowId.ToString(), RawInput));
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        var sourceRunId = (await start.Content.ReadFromJsonAsync<StartRunHttpResponse>())!.RunId;

        var sourceResponse = await client.GetAsync($"/api/v1/runs/{sourceRunId}");
        var sourceBody = await sourceResponse.Content.ReadAsStringAsync();
        AssertNoSecrets(sourceBody);

        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var rerun = await client.PostAsync($"/api/v1/runs/{sourceRunId}/rerun", null);
        Assert.Equal(HttpStatusCode.Accepted, rerun.StatusCode);
        var newRunId = (await rerun.Content.ReadFromJsonAsync<StartRunHttpResponse>())!.RunId;

        Assert.Equal(RawInput, await ScalarStringAsync("SELECT InputPayloadJson FROM execution.RunInputs WHERE RunId = @R;", ("@R", Guid.Parse(sourceRunId))));
        Assert.Equal(RawInput, await ScalarStringAsync("SELECT InputPayloadJson FROM execution.RunInputs WHERE RunId = @R;", ("@R", Guid.Parse(newRunId))));

        var newBody = await (await client.GetAsync($"/api/v1/runs/{newRunId}")).Content.ReadAsStringAsync();
        AssertNoSecrets(newBody);
        var newRun = JsonSerializer.Deserialize<RunSummaryHttpResponse>(newBody, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        AssertRedactedInput(newRun.InputPayloadJson);
    }

    /// <summary>Seeds a workflow with a promoted Dev version through the real Registry services, in this test's tenant.</summary>
    private async Task<Guid> SeedAndPromoteWorkflowAsync()
    {
        var workflowId = _runCleanup.Track(Guid.NewGuid());
        await TestSupport.RunAsTenantAsync(_factory.Services, _tenantId, async scoped =>
        {
            var registryDb = scoped.GetRequiredService<WorkflowRegistryDbContext>();
            registryDb.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
            {
                WorkflowId = workflowId,
                TenantId = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(_tenantId),
                Name = $"Redaction rerun workflow {workflowId:N}",
                CreatedBy = _userId,
                CreatedAt = DateTime.UtcNow,
            });
            await registryDb.SaveChangesAsync();

            var store = scoped.GetRequiredService<AgentPlatform.WorkflowRegistry.Application.Interfaces.IWorkflowDefinitionStore>();
            var graph = new AgentPlatform.WorkflowRegistry.Domain.Entities.WorkflowGraphDocument(
                "start",
                new[] { new AgentPlatform.WorkflowRegistry.Domain.Entities.GraphNode("start", "terminal", "Start", new Dictionary<string, string>()) },
                Array.Empty<AgentPlatform.WorkflowRegistry.Domain.Entities.GraphEdge>());
            var versionId = await store.SaveDraftAsync(
                new AgentPlatform.WorkflowRegistry.Domain.ValueObjects.WorkflowId(workflowId),
                graph,
                new AgentPlatform.WorkflowRegistry.Domain.ValueObjects.UserId(_userId));

            var approverUserId = FixedTestData.Users.MainChecker; // the fixed Test Main Approver; the promotion's maker-checker needs a user other than the author

            await scoped.GetRequiredService<AgentPlatform.WorkflowRegistry.Application.Interfaces.IPromotionService>()
                .PromoteAsync(versionId, AgentPlatform.WorkflowRegistry.Domain.ValueObjects.EnvironmentName.Dev, new AgentPlatform.WorkflowRegistry.Domain.ValueObjects.UserId(approverUserId));
        });

        return workflowId;
    }
}
