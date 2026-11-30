// File: RunStepDetailsIntegrationTests.cs
// Proves GET /api/v1/runs/{runId}/steps/{nodeId}?visit=N through the real Gateway host: real JWT
// validation and personas, the real controller, RunStepDetailsService, the REAL RunPayloadRedactor over
// the REAL shared DefaultRedactionFilter, the real redacting run reader and the REAL SqlRunStepUsageReader
// over the real SQL Server, with cost ledger rows written to observability.CostLedger.
//
// One seam is scripted because it sits outside this database: the engine history (IRunTraceSource), since a
// finished orchestration needs a live worker. The "real run" history is the one captured from a real run of
// the real orchestration (Unit/Fixtures/run-history-real-sample.json); the retry, loop and secret cases extend
// that exact event shape with what newer Runner builds record (RunHistoryContractTests in the Agent Runner
// suite pins those property names against the Runner itself).
//
// Cases: payloads from a real run's history; key-based, Bearer and fail-closed redaction and the 8,000
// character cut; attempts for a node that retried; usage split by visit; "no LLM calls" versus "not recorded";
// tenant scoping of the ledger; identical 404s; and that the polled timeline still carries no payloads.
// Queue step 16: the tests work in the fixed Test Main tenant (shared, parallel) with Acme Corp as the foreign tenant (only its Admin calls the routes; nothing is written there). The two tests that write
// cost ledger rows under the foreign tenant hold Test Isolation as that tenant instead (its purge removes the rows). Workflow names are unique and carry the "tst-" prefix; each assertion reads the test's own run.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.LlmGateway.Domain;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Run step details over the real host and real SQL Server.</summary>
public sealed class RunStepDetailsIntegrationTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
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

    /// <summary>A text filter that always throws, to prove redaction fails closed.</summary>
    private sealed class ThrowingFilter : IRunTextRedactionFilter
    {
        /// <inheritdoc />
        public string Redact(string content) => throw new InvalidOperationException("redaction is down");
    }

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public RunStepDetailsIntegrationTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Seeds two throwaway tenants, each with a user holding the Admin persona.</summary>
    public async Task InitializeAsync()
    {
        (_tenantId, _userId) = await TestSupport.CreateTestTenantAsync();
        (_otherTenantId, _otherUserId) = await TestSupport.CreateOtherTenantAsync();
    }

    /// <summary>Nothing to clean up: every row belongs to a throwaway tenant.</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>
    /// Switches the foreign tenant from Acme Corp (which no test may write to) to the held Test Isolation tenant, for a test that writes cost ledger rows under it. Take it first in the test: the
    /// returned lock purges the ledger rows when the test ends.
    /// </summary>
    /// <returns>The held Test Isolation lock; dispose it (await using) at the end of the test.</returns>
    /// <remarks>Steps: 1. Take the Isolation lock (its reset and purge run). 2. Point the foreign tenant at Test Isolation.</remarks>
    private async Task<TestSupport.IsolationLock> HoldIsolationAsRemoteTenantAsync()
    {
        var isolation = await TestSupport.IsolationLock.AcquireAsync();
        _otherTenantId = FixedTestData.TestIsolation;
        return isolation;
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

    /// <summary>Seeds a workflow version and a Running run for the tenant, returning the run id.</summary>
    private async Task<Guid> SeedRunAsync(Guid tenantId, Guid userId)
    {
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt)
            VALUES (@W, @T, @N, 'step details test', @U, SYSUTCDATETIME());
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@R, @T, @V, NULL, 'Running', @Rs, SYSUTCDATETIME(), NULL);",
            ("@W", workflowId), ("@T", tenantId), ("@N", FixedTestData.UniqueName("stepdetails")), ("@U", userId), ("@V", versionId), ("@R", runId), ("@Rs", runId.ToString()));
        return runId;
    }

    /// <summary>Writes one cost ledger row for a run, as the LLM Gateway would.</summary>
    private static Task LedgerAsync(Guid runId, Guid tenantId, Guid? nodeKey, DateTime recordedAtUtc, string model, int prompt, int completion, decimal cost) =>
        ExecAsync(@"
            INSERT INTO observability.CostLedger (CostLedgerId, RunId, TenantId, Provider, Model, PromptTokens, CompletionTokens, CostUsd, NodeKey, RecordedAt)
            VALUES (NEWID(), @R, @T, 'anthropic', @M, @P, @C, @U, @K, @At);",
            ("@R", runId), ("@T", tenantId), ("@M", model), ("@P", prompt), ("@C", completion), ("@U", cost), ("@K", nodeKey), ("@At", recordedAtUtc));

    private async Task<HttpClient> ClientAsync(WebApplicationFactory<Program> host, Guid? userId = null, Guid? tenantId = null)
    {
        var client = host.CreateClient();
        var tokenResponse = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(userId ?? _userId, tenantId ?? _tenantId));
        tokenResponse.EnsureSuccessStatusCode();
        var token = (await tokenResponse.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private WebApplicationFactory<Program> Host(string? history, bool failingRedaction = false) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var trace = new ScriptedTrace { History = history };
            services.AddScoped<IRunTraceSource>(_ => trace);
            if (failingRedaction)
            {
                services.AddScoped<IRunTextRedactionFilter, ThrowingFilter>();
            }
        }));

    private static string RealSample() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Unit", "Fixtures", "run-history-real-sample.json"));

    /// <summary>Builds a scheduled node activity event as the engine records it.</summary>
    private static string Scheduled(string nodeId, int eventId, string at, int visit = 1, int? attempt = null, int? max = null, Dictionary<string, string>? props = null, string? previous = null)
    {
        var properties = new Dictionary<string, object> { ["$type"] = "System.Collections.ObjectModel.ReadOnlyDictionary`2[[System.String],[System.String]]" };
        foreach (var (k, v) in props ?? new Dictionary<string, string>())
        {
            properties[k] = v;
        }

        var context = new Dictionary<string, object?>
        {
            ["NodeId"] = nodeId, ["NodeType"] = "toolkit.http", ["Properties"] = properties, ["NodeVisitCount"] = visit,
            ["PreviousOutputPayloadJson"] = previous, ["ExternalEventPayloadJson"] = null,
        };
        if (attempt is not null)
        {
            context["Attempt"] = attempt;
            context["MaxAttempts"] = max;
        }

        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["EventType"] = 4, ["Name"] = "AgentPlatform.AgentRunner.Infrastructure.Orchestration.NodeExecutionActivity", ["EventId"] = eventId,
            ["Timestamp"] = at, ["Input"] = JsonSerializer.Serialize(new object[] { context }),
        });
    }

    /// <summary>Builds a completed activity event.</summary>
    private static string Done(int scheduledId, string at, int status, string? output = null, int? category = null, string? error = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["EventType"] = 5, ["TaskScheduledId"] = scheduledId, ["Timestamp"] = at,
            ["Result"] = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["NodeId"] = "x", ["Status"] = status, ["OutputPayloadJson"] = output, ["OutputSummary"] = null,
                ["ErrorCategory"] = category, ["ErrorMessage"] = error, ["ExternalEventName"] = null,
            }),
        });

    private static string History(params string[] events) => "[" + string.Join(",", events) + "]";

    private static async Task<RunStepDetailsHttpResponse> GetOkAsync(HttpClient client, Guid runId, string nodeId, int visit = 1)
    {
        var response = await client.GetAsync($"/api/v1/runs/{runId}/steps/{nodeId}?visit={visit}");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        return JsonSerializer.Deserialize<RunStepDetailsHttpResponse>(body, Web)!;
    }

    /// <summary>The payloads, attempt and error of steps come from a real run's recorded history.</summary>
    [Fact]
    public async Task StepDetails_FromARealRunsHistory_HasPayloadsAttemptsAndErrors()
    {
        var runId = await SeedRunAsync(_tenantId, _userId);
        using var client = await ClientAsync(Host(RealSample()));

        var echo = await GetOkAsync(client, runId, "a");
        var failing = await GetOkAsync(client, runId, "f");

        Assert.Equal("test.echo", echo.NodeType);
        Assert.Equal("Succeeded", echo.State);
        Assert.Equal("{\"node\":\"a\"}", echo.Output);
        Assert.Null(echo.Input);
        Assert.Single(echo.Attempts);
        Assert.True(failing.Input!.Contains("\"previousOutput\":{\"node\":\"a\"}", StringComparison.Ordinal));
        Assert.Equal("Failed", failing.State);
        Assert.Equal("ToolFailure", failing.Attempts[0].ErrorCategory);
        Assert.Equal("f failed on purpose", failing.Attempts[0].ErrorMessage);
        Assert.False(echo.InputTruncated || echo.OutputTruncated || failing.InputWithheld);
    }

    /// <summary>Key-based and Bearer redaction apply to input, output and errors; the response holds no raw secret anywhere.</summary>
    [Fact]
    public async Task StepDetails_RedactsKeysBearerAndEmails_InInputOutputAndErrors()
    {
        var runId = await SeedRunAsync(_tenantId, _userId);
        var props = new Dictionary<string, string>
        {
            ["Url"] = "https://api.example.test/x",
            ["Headers"] = "{\"Authorization\":\"Bearer abcdefgh12345678\",\"X-Note\":\"curl -H 'Authorization: Bearer zzzzYYYY99998888'\"}",
            ["ApiKey"] = "key-ZZZ-0000-1111-2222",
        };
        var history = History(
            Scheduled("call", 1, "2026-11-03T10:00:00Z", props: props, previous: "{\"customer\":\"jane.doe@example.com\",\"password\":\"Sup3r-Secret-Pw-9911\"}"),
            Done(1, "2026-11-03T10:00:01Z", 1, output: "{\"clientSecret\":\"hush-hush-12345\",\"keep\":\"visible\"}", category: 1, error: "401 using token=tok3nvalue98765432"));
        using var client = await ClientAsync(Host(history));

        var response = await client.GetAsync($"/api/v1/runs/{runId}/steps/call?visit=1");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        foreach (var secret in new[] { "abcdefgh12345678", "zzzzYYYY99998888", "key-ZZZ-0000-1111-2222", "jane.doe@example.com", "Sup3r-Secret-Pw-9911", "hush-hush-12345", "tok3nvalue98765432" })
        {
            Assert.DoesNotContain(secret, body);
        }

        var details = JsonSerializer.Deserialize<RunStepDetailsHttpResponse>(body, Web)!;
        using var input = JsonDocument.Parse(details.Input!);
        Assert.Equal("[REDACTED]", input.RootElement.GetProperty("properties").GetProperty("ApiKey").GetString());
        Assert.Equal("[REDACTED]", input.RootElement.GetProperty("previousOutput").GetProperty("password").GetString());
        Assert.Contains("visible", details.Output);
    }

    /// <summary>A connector body held as a JSON string (output) and a JSON-string property (input) are redacted inside the string.</summary>
    [Fact]
    public async Task StepDetails_RedactsSecretsInsideJsonStrings_InInputAndOutput()
    {
        var runId = await SeedRunAsync(_tenantId, _userId);
        const string jwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U";
        var props = new Dictionary<string, string>
        {
            ["Url"] = "https://api.example.test/x",
            ["Body"] = "{\"user\":\"sam\",\"password\":\"hunter2hunter2\"}",
        };
        var output = JsonSerializer.Serialize(new { statusCode = 200, body = "{\"access_token\":\"" + jwt + "\",\"note\":\"{\\\"apiKey\\\":\\\"sk-abcdefgh12345\\\"}\"}" });
        var history = History(
            Scheduled("call", 1, "2026-11-03T10:00:00Z", props: props),
            Done(1, "2026-11-03T10:00:01Z", 0, output: output));
        using var client = await ClientAsync(Host(history));

        var response = await client.GetAsync($"/api/v1/runs/{runId}/steps/call?visit=1");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        foreach (var secret in new[] { "hunter2hunter2", "eyJhbGci", "dozjgNryP4J3", "sk-abcdefgh12345" })
        {
            Assert.DoesNotContain(secret, body);
        }

        var details = JsonSerializer.Deserialize<RunStepDetailsHttpResponse>(body, Web)!;
        Assert.Contains("sam", details.Input);
        Assert.Contains("200", details.Output);
    }

    /// <summary>When the redaction filter throws, the real redactor fails closed: the payload fields are withheld and flagged, never shown raw.</summary>
    [Fact]
    public async Task StepDetails_WhenRedactionFails_WithholdsPayloads()
    {
        var runId = await SeedRunAsync(_tenantId, _userId);
        var history = History(
            Scheduled("call", 1, "2026-11-03T10:00:00Z", props: new Dictionary<string, string> { ["Note"] = "plain-but-unfilterable" }, previous: "not-json raw text"),
            Done(1, "2026-11-03T10:00:01Z", 0, output: "raw output text"));
        using var client = await ClientAsync(Host(history, failingRedaction: true));

        var response = await client.GetAsync($"/api/v1/runs/{runId}/steps/call?visit=1");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("plain-but-unfilterable", body);
        Assert.DoesNotContain("raw output text", body);
        var details = JsonSerializer.Deserialize<RunStepDetailsHttpResponse>(body, Web)!;
        Assert.Null(details.Input);
        Assert.True(details.InputWithheld);
        Assert.Null(details.Output);
        Assert.True(details.OutputWithheld);
    }

    /// <summary>A payload past 8,000 characters is cut and flagged, and a secret straddling the cut is redacted before it.</summary>
    [Fact]
    public async Task StepDetails_LongOutput_IsCutAt8000_AndASecretStraddlingTheCutNeverEscapes()
    {
        var runId = await SeedRunAsync(_tenantId, _userId);
        // Raw output is {"note":"<filler> token=<secret> tail"}; the secret starts a few characters before the 8,000 mark.
        var filler = new string('x', 7990 - "{\"note\":\"".Length);
        var output = "{\"note\":\"" + filler + " token=ABCDEFGHIJKLMNOPQRSTUVWXYZ0123 tail\"}";
        var history = History(Scheduled("call", 1, "2026-11-03T10:00:00Z"), Done(1, "2026-11-03T10:00:01Z", 0, output: output));
        using var client = await ClientAsync(Host(history));

        var details = await GetOkAsync(client, runId, "call");

        Assert.True(details.OutputTruncated);
        Assert.Equal(RunStepDetailsService.MaxPayloadLength, details.Output!.Length);
        Assert.DoesNotContain("ABCDEF", details.Output);
        Assert.False(details.InputTruncated);
    }

    /// <summary>A node that retried shows each attempt with its number, the maximum, its own outcome and its redacted error.</summary>
    [Fact]
    public async Task StepDetails_RetriedNode_ShowsEveryAttempt()
    {
        var runId = await SeedRunAsync(_tenantId, _userId);
        var history = History(
            Scheduled("call", 1, "2026-11-03T10:00:00Z", attempt: 1, max: 3), Done(1, "2026-11-03T10:00:01Z", 1, category: 0, error: "timeout for jane.doe@example.com"),
            Scheduled("call", 2, "2026-11-03T10:00:04Z", attempt: 2, max: 3), Done(2, "2026-11-03T10:00:05Z", 1, category: 0, error: "timeout again"),
            Scheduled("call", 3, "2026-11-03T10:00:10Z", attempt: 3, max: 3), Done(3, "2026-11-03T10:00:11Z", 0, output: "{\"ok\":true}"));
        using var client = await ClientAsync(Host(history));

        var details = await GetOkAsync(client, runId, "call");

        Assert.Equal(new[] { 1, 2, 3 }, details.Attempts.Select(a => a.Attempt));
        Assert.All(details.Attempts, a => Assert.Equal(3, a.MaxAttempts));
        Assert.Equal(new[] { "Failed", "Failed", "Succeeded" }, details.Attempts.Select(a => a.Outcome));
        Assert.Equal("timeout for [REDACTED_EMAIL]", details.Attempts[0].ErrorMessage);
        Assert.Equal("Transient", details.Attempts[1].ErrorCategory);
        Assert.Equal("{\"ok\":true}", details.Output);
        Assert.Equal("Succeeded", details.State);
        Assert.Equal(DateTime.Parse("2026-11-03T10:00:11Z").ToUniversalTime(), details.CompletedAt!.Value.ToUniversalTime());
    }

    /// <summary>A node visited twice reads each visit's own calls from the ledger, split by the visit's time window; other nodes, runs and tenants never count.</summary>
    [Fact]
    public async Task StepDetails_Usage_IsSplitByVisit_AndScopedToRunNodeAndTenant()
    {
        await using var isolation = await HoldIsolationAsRemoteTenantAsync();
        var runId = await SeedRunAsync(_tenantId, _userId);
        var otherRunId = await SeedRunAsync(_tenantId, _userId);
        var fix = NodeKey.FromNodeId("fix");
        DateTime T(string s) => DateTime.Parse("2026-11-03T10:00:" + s, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);

        await LedgerAsync(runId, _tenantId, fix, T("02Z"), "claude-a", 10, 1, 0.01m);       // visit 1
        await LedgerAsync(runId, _tenantId, fix, T("12Z"), "claude-b", 20, 2, 0.02m);       // visit 2
        await LedgerAsync(runId, _tenantId, fix, T("13Z"), "claude-b", 30, 3, 0.03m);       // visit 2
        await LedgerAsync(runId, _tenantId, NodeKey.FromNodeId("other"), T("02Z"), "claude-z", 999, 999, 9m); // another node
        await LedgerAsync(otherRunId, _tenantId, fix, T("02Z"), "claude-y", 888, 888, 8m);  // another run
        await LedgerAsync(runId, _otherTenantId, fix, T("02Z"), "claude-x", 777, 777, 7m);  // same run id under another tenant

        var history = History(
            Scheduled("fix", 1, "2026-11-03T10:00:00Z", visit: 1), Done(1, "2026-11-03T10:00:04Z", 0),
            Scheduled("fix", 2, "2026-11-03T10:00:10Z", visit: 2), Done(2, "2026-11-03T10:00:14Z", 0));
        using var client = await ClientAsync(Host(history));

        var visit1 = await GetOkAsync(client, runId, "fix", 1);
        var visit2 = await GetOkAsync(client, runId, "fix", 2);

        Assert.True(visit1.UsageRecorded);
        Assert.Equal(1, visit1.Usage!.CallCount);
        Assert.Equal("claude-a", visit1.Usage.Calls[0].Model);
        Assert.Equal(10, visit1.Usage.TotalPromptTokens);

        Assert.True(visit2.UsageRecorded);
        Assert.Equal(2, visit2.Usage!.CallCount);
        Assert.Equal(new[] { "claude-b", "claude-b" }, visit2.Usage.Calls.Select(c => c.Model));
        Assert.Equal(50, visit2.Usage.TotalPromptTokens);
        Assert.Equal(5, visit2.Usage.TotalCompletionTokens);
        Assert.Equal(0.05m, visit2.Usage.TotalCostUsd);
    }

    /// <summary>A step that made no LLM calls reads "recorded, null"; a run with ledger rows from before node keys reads "not recorded".</summary>
    [Fact]
    public async Task StepDetails_NoLlmCalls_DiffersFromNotRecorded()
    {
        var noCallsRun = await SeedRunAsync(_tenantId, _userId);
        var legacyRun = await SeedRunAsync(_tenantId, _userId);
        await LedgerAsync(legacyRun, _tenantId, nodeKey: null, DateTime.UtcNow, "claude-old", 5, 5, 0.01m);
        var history = History(Scheduled("call", 1, "2026-11-03T10:00:00Z"), Done(1, "2026-11-03T10:00:01Z", 0));
        using var client = await ClientAsync(Host(history));

        var none = await GetOkAsync(client, noCallsRun, "call");
        var legacy = await GetOkAsync(client, legacyRun, "call");

        Assert.True(none.UsageRecorded);
        Assert.Null(none.Usage);
        Assert.False(legacy.UsageRecorded);
        Assert.Null(legacy.Usage);
    }

    /// <summary>Another tenant's run, a missing run, a malformed run id, an unknown node and an unknown visit all return one identical 404.</summary>
    [Fact]
    public async Task StepDetails_ForeignMissingAndUnknownSteps_ReturnTheSame404()
    {
        var runId = await SeedRunAsync(_tenantId, _userId);
        var history = History(Scheduled("call", 1, "2026-11-03T10:00:00Z"), Done(1, "2026-11-03T10:00:01Z", 0, output: "{\"secret\":\"x\"}"));
        var host = Host(history);
        using var owner = await ClientAsync(host);
        using var foreigner = await ClientAsync(host, _otherUserId, _otherTenantId);

        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/v1/runs/{runId}/steps/call?visit=1")).StatusCode);

        var cases = new (HttpClient Client, string Path)[]
        {
            (foreigner, $"/api/v1/runs/{runId}/steps/call?visit=1"),   // another tenant's run
            (owner, $"/api/v1/runs/{Guid.NewGuid()}/steps/call?visit=1"), // no such run
            (owner, "/api/v1/runs/not-a-guid/steps/call?visit=1"),     // malformed run id
            (owner, $"/api/v1/runs/{runId}/steps/missing?visit=1"),    // unknown node
            (owner, $"/api/v1/runs/{runId}/steps/call?visit=2"),       // unknown visit
            (owner, $"/api/v1/runs/{runId}/steps/call?visit=0"),       // invalid visit
        };
        var bodies = new List<string>();
        foreach (var (client, path) in cases)
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            bodies.Add($"{root.GetProperty("status")}|{root.GetProperty("title")}|{(root.TryGetProperty("detail", out var d) ? d.ToString() : string.Empty)}|{root.GetProperty("type")}");
        }

        Assert.Single(bodies.Distinct());
    }

    /// <summary>The polled timeline still carries no payloads: a step's output appears in step details only.</summary>
    [Fact]
    public async Task Timeline_StillCarriesNoPayloads()
    {
        var runId = await SeedRunAsync(_tenantId, _userId);
        var history = History(
            Scheduled("call", 1, "2026-11-03T10:00:00Z", previous: "{\"marker\":\"INPUT-MARKER-1\"}"),
            Done(1, "2026-11-03T10:00:01Z", 0, output: "{\"marker\":\"OUTPUT-MARKER-1\"}"));
        using var client = await ClientAsync(Host(history));

        var timeline = await client.GetStringAsync($"/api/v1/runs/{runId}/timeline");
        var details = await client.GetStringAsync($"/api/v1/runs/{runId}/steps/call?visit=1");

        Assert.Contains("\"call\"", timeline);
        Assert.DoesNotContain("INPUT-MARKER-1", timeline);
        Assert.DoesNotContain("OUTPUT-MARKER-1", timeline);
        Assert.Contains("OUTPUT-MARKER-1", details);
    }

    /// <summary>The real reader: tenant is part of the query, window bounds are inclusive, an open window has no upper bound, and totals cover every row even when the list is capped.</summary>
    [Fact]
    public async Task SqlRunStepUsageReader_RealDatabase_ScopesByTenantAndWindow_AndCapsTheList()
    {
        await using var isolation = await HoldIsolationAsRemoteTenantAsync();
        var runId = await SeedRunAsync(_tenantId, _userId);
        var key = NodeKey.FromNodeId("loop-body");
        var start = new DateTime(2026, 11, 3, 11, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < SqlRunStepUsageReader.MaxListedCalls + 5; i++)
        {
            await LedgerAsync(runId, _tenantId, key, start.AddSeconds(i), "m", 1, 2, 0.001m);
        }

        await LedgerAsync(runId, _tenantId, key, start.AddHours(-1), "before-window", 1, 1, 1m);
        await LedgerAsync(runId, _otherTenantId, key, start, "foreign", 1000, 1000, 5m);
        var reader = new SqlRunStepUsageReader(TestSupport.ConnectionString);
        var total = SqlRunStepUsageReader.MaxListedCalls + 5;

        var all = await reader.ReadAsync(new RunId(runId), new TenantId(_tenantId), "loop-body", start, null);
        var bounded = await reader.ReadAsync(new RunId(runId), new TenantId(_tenantId), "loop-body", start, start.AddSeconds(9));
        var foreign = await reader.ReadAsync(new RunId(runId), new TenantId(_otherTenantId), "loop-body", start, null);

        Assert.Equal(total, all.CallCount);
        Assert.Equal(SqlRunStepUsageReader.MaxListedCalls, all.Calls.Count);
        Assert.Equal(total, all.TotalPromptTokens);
        Assert.Equal(total * 2L, all.TotalCompletionTokens);
        Assert.Equal(total * 0.001m, all.TotalCostUsd);
        Assert.All(all.Calls, c => Assert.Equal("m", c.Model));
        Assert.Equal(10, bounded.CallCount); // seconds 0..9, both ends inclusive
        Assert.Equal(1, foreign.CallCount);   // only the other tenant's own row
        Assert.Equal("foreign", foreign.Calls[0].Model);
        Assert.False(all.RunHasUnattributedRows);
    }
}
