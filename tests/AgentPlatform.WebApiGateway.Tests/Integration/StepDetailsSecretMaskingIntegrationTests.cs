// File: StepDetailsSecretMaskingIntegrationTests.cs
// build-asset-secrets: GET /api/v1/runs/{runId}/steps/{nodeId}?visit=N and the run timeline through the real
// Gateway host, with the REAL RunSecretMaskerFactory, the REAL SqlSecretAssetNameReader and real
// assets.Assets rows (written to the real database), the REAL redactor and URL query remover. Only the engine
// history (IRunTraceSource) is scripted, because a finished orchestration needs a live worker. The scripted
// history carries a ResolveAssetsActivity result in exactly the shape the Agent Runner records (including the
// engine's "$type" markers), and the old shape with no IsSecret field.
//
// Cases: a bound secret is withheld as a top-level property, embedded in a longer string, nested in JSON held
// in a string, echoed in an output and quoted in an error message, and its property is listed; an asset
// flagged secret AFTER the run (the run recorded IsSecret false) is withheld too, and was not before the flag;
// another tenant's flag does not affect this tenant; old histories (no IsSecret field, no ResolveAssets
// event) still render; an unreadable asset result withholds the payloads; URL query strings are removed
// including nested ones; and the timeline's error messages are masked from the same history.
// Revision 1: the run-level output (GET /runs/{id}) is masked too when the last node echoes a bound secret, the
// run list carries no output, the timeline shows none of it, and a failing name lookup withholds the run output.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Step details secret masking and URL query removal over the real host and database.</summary>
public sealed class StepDetailsSecretMaskingIntegrationTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private const string Secret = "tok-SECRET-8841-zQ";
    private const string Marker = "[secret withheld]";
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;
    private Guid _tenantId;
    private Guid _userId;
    private TestSupport.IsolationLock _lock = null!;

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
    public StepDetailsSecretMaskingIntegrationTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>
    /// Locks the fixed Test Settings tenant (the assets here are named tenant-wide, such as "ApiKey", and their secret flag is flipped, so the tenant must be this
    /// test's alone) and uses its fixed Admin user.
    /// </summary>
    /// <remarks>Steps: 1. Take the Settings lock (the purge removes assets, workflows and runs a crashed holder left). 2. Use the Settings tenant and its Admin.</remarks>
    public async Task InitializeAsync()
    {
        _lock = await TestSupport.IsolationLock.AcquireAsync(FixedTestData.TestSettings);
        (_tenantId, _userId) = (FixedTestData.TestSettings, FixedTestData.Users.SettingsAdmin);
    }

    /// <summary>Removes the assets, workflows and runs this test seeded in the Settings tenant and releases the lock.</summary>
    /// <returns>A task that completes when the lock is released.</returns>
    public async Task DisposeAsync() => await _lock.DisposeAsync();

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

    private static Task SeedAssetAsync(Guid tenantId, string name, string value, bool isSecret) =>
        ExecAsync(
            "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, TextValue, IsSecret, CreatedAt, UpdatedAt) VALUES (NEWID(), @T, NULL, @N, 1, @V, @S, SYSUTCDATETIME(), SYSUTCDATETIME());",
            ("@T", tenantId), ("@N", name), ("@V", value), ("@S", isSecret));

    private static Task FlagAssetAsync(Guid tenantId, string name, bool isSecret) =>
        ExecAsync("UPDATE assets.Assets SET IsSecret = @S WHERE TenantId = @T AND Name = @N;", ("@T", tenantId), ("@N", name), ("@S", isSecret));

    private async Task<Guid> SeedRunAsync()
    {
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt)
            VALUES (@W, @T, @N, 'secret masking test', @U, SYSUTCDATETIME());
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@R, @T, @V, NULL, 'Running', @Rs, SYSUTCDATETIME(), NULL);",
            ("@W", workflowId), ("@T", _tenantId), ("@N", $"Secret masking {workflowId:N}"), ("@U", _userId), ("@V", versionId), ("@R", runId), ("@Rs", runId.ToString()));
        return runId;
    }

    private async Task<HttpClient> ClientAsync(string? history)
    {
        var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var trace = new ScriptedTrace { History = history };
            services.AddScoped<IRunTraceSource>(_ => trace);
        }));
        var client = host.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(_userId, _tenantId));
        response.EnsureSuccessStatusCode();
        var token = (await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    // ------------------------------------------------------------------ history builders

    private static string LookupScheduled() => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["EventType"] = 4, ["EventId"] = 0, ["Timestamp"] = "2026-11-10T09:59:59Z",
        ["Name"] = "AgentPlatform.AgentRunner.Infrastructure.Orchestration.ResolveAssetsActivity",
        ["Input"] = "[{}]",
    });

    /// <summary>The recorded lookup result in the Runner's wire shape (with the engine's type markers); <paramref name="isSecret"/> null leaves the field out (an old record).</summary>
    private static string LookupCompleted(string assetName, string textValue, bool? isSecret) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["EventType"] = 5, ["TaskScheduledId"] = 0, ["Timestamp"] = "2026-11-10T09:59:59Z",
        ["Result"] = "{\"$type\":\"AgentPlatform.AgentRunner.Infrastructure.Orchestration.ResolveAssetsResult, AgentPlatform.AgentRunner.Infrastructure\","
            + "\"Assets\":{\"$type\":\"System.Collections.Generic.Dictionary`2[[System.String, System.Private.CoreLib],[AgentPlatform.AgentRunner.Application.Bindings.AssetBindingValue, AgentPlatform.AgentRunner.Application]], System.Private.CoreLib\","
            + JsonSerializer.Serialize(assetName) + ":{\"$type\":\"AgentPlatform.AgentRunner.Application.Bindings.AssetBindingValue, AgentPlatform.AgentRunner.Application\",\"Kind\":0,\"ValueJson\":"
            + JsonSerializer.Serialize(JsonSerializer.Serialize(textValue))
            + (isSecret is null ? string.Empty : ",\"IsSecret\":" + (isSecret.Value ? "true" : "false")) + "}}}",
    });

    private static string NodeScheduled(Dictionary<string, string> props, string? previous = null)
    {
        var properties = new Dictionary<string, object> { ["$type"] = "System.Collections.ObjectModel.ReadOnlyDictionary`2[[System.String],[System.String]]" };
        foreach (var (k, v) in props)
        {
            properties[k] = v;
        }

        var context = new Dictionary<string, object?>
        {
            ["NodeId"] = "call", ["NodeType"] = "toolkit.http", ["Properties"] = properties, ["NodeVisitCount"] = 1,
            ["PreviousOutputPayloadJson"] = previous, ["ExternalEventPayloadJson"] = null,
        };
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["EventType"] = 4, ["Name"] = "AgentPlatform.AgentRunner.Infrastructure.Orchestration.NodeExecutionActivity", ["EventId"] = 1,
            ["Timestamp"] = "2026-11-10T10:00:00Z", ["Input"] = JsonSerializer.Serialize(new object[] { context }),
        });
    }

    private static string NodeDone(string? output, int status = 0, string? error = null) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["EventType"] = 5, ["TaskScheduledId"] = 1, ["Timestamp"] = "2026-11-10T10:00:01Z",
        ["Result"] = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["NodeId"] = "call", ["Status"] = status, ["OutputPayloadJson"] = output, ["OutputSummary"] = null,
            ["ErrorCategory"] = status == 1 ? 1 : null, ["ErrorMessage"] = error, ["ExternalEventName"] = null,
        }),
    });

    private static string History(params string[] events) => "[" + string.Join(",", events) + "]";

    private static async Task<(string Body, RunStepDetailsHttpResponse Details)> GetAsync(HttpClient client, Guid runId)
    {
        var response = await client.GetAsync($"/api/v1/runs/{runId}/steps/call?visit=1");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        return (body, JsonSerializer.Deserialize<RunStepDetailsHttpResponse>(body, Web)!);
    }

    private static string SecretRun(string assetName, bool? snapshotIsSecret) => History(
        LookupScheduled(),
        LookupCompleted(assetName, Secret, snapshotIsSecret),
        NodeScheduled(
            new Dictionary<string, string>
            {
                ["Key"] = Secret,
                ["Greeting"] = $"hello {Secret} again",
                ["Body"] = JsonSerializer.Serialize(new { auth = $"Bearer-less {Secret}", deeper = JsonSerializer.Serialize(new { v = Secret }) }),
                ["Url"] = "https://api.example.test/v1/x?sig=CAPABILITY&k=1",
            },
            previous: JsonSerializer.Serialize(new { upstream = $"prev {Secret}" })),
        NodeDone(JsonSerializer.Serialize(new { echoed = $"server saw {Secret}", callback = "https://cb.example.test/h?token=ZZZ#frag" }), 1, $"HTTP 401 for credential {Secret}"));

    // ------------------------------------------------------------------ tests

    /// <summary>A bound secret is withheld in every place it can appear in a step, and its property is listed.</summary>
    [Fact]
    public async Task BoundSecret_IsWithheld_InPropertyEmbeddedNestedOutputAndError()
    {
        await SeedAssetAsync(_tenantId, "ApiKey", Secret, isSecret: true);
        var runId = await SeedRunAsync();
        using var client = await ClientAsync(SecretRun("ApiKey", snapshotIsSecret: true));

        var (body, details) = await GetAsync(client, runId);

        Assert.DoesNotContain(Secret, body);
        Assert.Equal(new[] { "Key" }, details.WithheldProperties);

        using var input = JsonDocument.Parse(details.Input!);
        var properties = input.RootElement.GetProperty("properties");
        Assert.Equal(Marker, properties.GetProperty("Key").GetString());
        Assert.Equal($"hello {Marker} again", properties.GetProperty("Greeting").GetString());
        using var nestedBody = JsonDocument.Parse(properties.GetProperty("Body").GetString()!);
        Assert.Equal($"Bearer-less {Marker}", nestedBody.RootElement.GetProperty("auth").GetString());
        using var deeper = JsonDocument.Parse(nestedBody.RootElement.GetProperty("deeper").GetString()!);
        Assert.Equal(Marker, deeper.RootElement.GetProperty("v").GetString());
        Assert.Equal($"prev {Marker}", input.RootElement.GetProperty("previousOutput").GetProperty("upstream").GetString());
        Assert.Contains($"server saw {Marker}", details.Output);
        Assert.Contains(Marker, details.Attempts[0].ErrorMessage);
    }

    /// <summary>A run that recorded IsSecret false is masked once the asset is flagged secret, and was not masked before.</summary>
    [Fact]
    public async Task AssetFlaggedSecretAfterTheRun_IsWithheldToo()
    {
        var name = $"Late{Guid.NewGuid():N}"[..16];
        await SeedAssetAsync(_tenantId, name, Secret, isSecret: false);
        var runId = await SeedRunAsync();
        var history = SecretRun(name, snapshotIsSecret: false);
        using var client = await ClientAsync(history);

        var (beforeBody, before) = await GetAsync(client, runId);
        Assert.Contains(Secret, beforeBody);
        Assert.Empty(before.WithheldProperties);

        await FlagAssetAsync(_tenantId, name, isSecret: true);

        var (afterBody, after) = await GetAsync(client, runId);
        Assert.DoesNotContain(Secret, afterBody);
        Assert.Equal(new[] { "Key" }, after.WithheldProperties);
    }

    /// <summary>The old record shape (no IsSecret field) is masked the same way once the name is flagged.</summary>
    [Fact]
    public async Task OldRecordShape_WithoutIsSecret_IsMaskedWhenFlaggedNow()
    {
        await SeedAssetAsync(_tenantId, "OldKey", Secret, isSecret: true);
        var runId = await SeedRunAsync();
        using var client = await ClientAsync(SecretRun("OldKey", snapshotIsSecret: null));

        var (body, details) = await GetAsync(client, runId);

        Assert.DoesNotContain(Secret, body);
        Assert.Equal(new[] { "Key" }, details.WithheldProperties);
    }

    /// <summary>Another tenant flagging the same name secret changes nothing for this tenant (names are read per tenant).</summary>
    [Fact]
    public async Task AnotherTenantsFlag_DoesNotMaskThisTenantsRun()
    {
        var (otherTenantId, _) = await TestSupport.CreateOtherTenantAsync();
        var name = $"Shared{Guid.NewGuid():N}"[..16];
        await SeedAssetAsync(_tenantId, name, Secret, isSecret: false);
        await SeedAssetAsync(otherTenantId, name, "other", isSecret: true);
        try
        {
            var runId = await SeedRunAsync();
            using var client = await ClientAsync(SecretRun(name, snapshotIsSecret: false));

            var (body, details) = await GetAsync(client, runId);

            Assert.Contains(Secret, body);
            Assert.Empty(details.WithheldProperties);
        }
        finally
        {
            // The other tenant is the shared Acme Corp: remove the uniquely named asset this test put there.
            await ExecAsync("DELETE FROM assets.Assets WHERE TenantId = @T AND Name = @N;", ("@T", otherTenantId), ("@N", name));
        }
    }

    /// <summary>Old histories (no asset lookup event) and runs binding only plain assets still render, with an empty list of withheld properties.</summary>
    [Fact]
    public async Task OldHistories_StillRender()
    {
        var runId = await SeedRunAsync();

        using var noLookup = await ClientAsync(History(
            NodeScheduled(new Dictionary<string, string> { ["Url"] = "https://api.example.test/x", ["Greeting"] = "hello" }),
            NodeDone("{\"ok\":true}")));
        var (_, plainDetails) = await GetAsync(noLookup, runId);
        Assert.Contains("hello", plainDetails.Input);
        Assert.Equal("{\"ok\":true}", plainDetails.Output);
        Assert.Empty(plainDetails.WithheldProperties);

        using var plainAsset = await ClientAsync(History(
            LookupScheduled(),
            LookupCompleted("Plain", "visible-value", null),
            NodeScheduled(new Dictionary<string, string> { ["Greeting"] = "visible-value" }),
            NodeDone("{\"ok\":true}")));
        var (_, withPlain) = await GetAsync(plainAsset, runId);
        Assert.Contains("visible-value", withPlain.Input);
        Assert.Empty(withPlain.WithheldProperties);
    }

    /// <summary>A recorded asset result that cannot be read withholds the payloads instead of showing them.</summary>
    [Fact]
    public async Task UnreadableAssetResult_WithholdsPayloads()
    {
        var runId = await SeedRunAsync();
        var broken = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["EventType"] = 5, ["TaskScheduledId"] = 0, ["Timestamp"] = "2026-11-10T09:59:59Z", ["Result"] = "{\"Assets\":42}",
        });
        using var client = await ClientAsync(History(
            LookupScheduled(), broken,
            NodeScheduled(new Dictionary<string, string> { ["Key"] = Secret }),
            NodeDone("{\"ok\":true}", 1, "boom")));

        var (body, details) = await GetAsync(client, runId);

        Assert.True(details.InputWithheld);
        Assert.True(details.OutputWithheld);
        Assert.Null(details.Input);
        Assert.Null(details.Output);
        Assert.DoesNotContain(Secret, body);
    }

    /// <summary>Query strings and fragments are removed from input and output URLs, including URLs nested in JSON held in strings and URLs inside longer text.</summary>
    [Fact]
    public async Task UrlQueryStrings_AreRemoved_IncludingNestedOnes()
    {
        var runId = await SeedRunAsync();
        var props = new Dictionary<string, string>
        {
            ["Url"] = "https://api.example.test/v1/weather?appid=KEY123&q=Paris",
            ["Note"] = "call https://x.example.test/y?sig=abc now",
            ["Body"] = JsonSerializer.Serialize(new { callback = "https://cb.example.test/hook?token=NESTED1#top", more = JsonSerializer.Serialize(new { u = "http://deep.example.test:8080/p/q?z=DEEP2" }) }),
            ["Plain"] = "https://clean.example.test/a/b",
            ["Userinfo"] = "https://user:hunter2pass@host.example.test/p",
        };
        using var client = await ClientAsync(History(
            NodeScheduled(props),
            NodeDone(JsonSerializer.Serialize(new { link = "https://out.example.test/r?X-Amz-Signature=OUTSIG&a=1", text = "see https://t.example.test/z?k=v." }))));

        var (body, details) = await GetAsync(client, runId);

        foreach (var leak in new[] { "KEY123", "sig=abc", "NESTED1", "DEEP2", "OUTSIG", "k=v.", "hunter2pass" })
        {
            Assert.DoesNotContain(leak, body);
        }

        using var input = JsonDocument.Parse(details.Input!);
        var properties = input.RootElement.GetProperty("properties");
        Assert.Equal("https://api.example.test/v1/weather?[query removed]", properties.GetProperty("Url").GetString());
        Assert.Equal("call https://x.example.test/y?[query removed] now", properties.GetProperty("Note").GetString());
        Assert.Equal("https://clean.example.test/a/b", properties.GetProperty("Plain").GetString());
        Assert.Equal("https://host.example.test/p", properties.GetProperty("Userinfo").GetString());
        Assert.Contains("http://deep.example.test:8080/p/q?[query removed]", properties.GetProperty("Body").GetString());
        using var output = JsonDocument.Parse(details.Output!);
        Assert.Equal("https://out.example.test/r?[query removed]", output.RootElement.GetProperty("link").GetString());
    }

    /// <summary>The polled timeline masks a secret quoted in a node's error message, using the same history.</summary>
    [Fact]
    public async Task Timeline_MasksASecretInANodeErrorMessage()
    {
        await SeedAssetAsync(_tenantId, "TlKey", Secret, isSecret: true);
        var runId = await SeedRunAsync();
        using var client = await ClientAsync(SecretRun("TlKey", snapshotIsSecret: true));

        var timeline = await client.GetStringAsync($"/api/v1/runs/{runId}/timeline");

        Assert.DoesNotContain(Secret, timeline);
        Assert.Contains(Marker, timeline);
    }

    // ------------------------------------------------------------------ revision 1: run-level output

    /// <summary>Engine view of the run: reports it completed with a scripted output.</summary>
    private sealed class OutputDispatcher : IWorkflowRunDispatcher
    {
        /// <summary>The output the engine reports.</summary>
        public string? Output { get; set; }

        /// <inheritdoc />
        public Task DispatchAsync(RunId runId, WorkflowVersionId workflowVersionId, string inputPayloadJson, CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public Task<(RunStatus? Status, string? OutputPayloadJson)> GetStatusAsync(RunId runId, CancellationToken cancellationToken = default) =>
            Task.FromResult(((RunStatus?)RunStatus.Completed, Output));

        /// <inheritdoc />
        public Task<bool> TryRaiseCancelAsync(RunId runId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    /// <summary>A name reader that always fails, to prove the run output fails closed.</summary>
    private sealed class FailingNameReader : ISecretAssetNameReader
    {
        /// <inheritdoc />
        public Task<IReadOnlyCollection<string>> GetSecretNamesAsync(TenantId tenantId, IReadOnlyCollection<string> names, CancellationToken cancellationToken = default) =>
            Task.FromException<IReadOnlyCollection<string>>(new InvalidOperationException("db down"));
    }

    private async Task<HttpClient> RunClientAsync(string history, string output, bool failingNameLookup)
    {
        var dispatcher = new OutputDispatcher { Output = output };
        var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var trace = new ScriptedTrace { History = history };
            services.AddScoped<IRunTraceSource>(_ => trace);
            services.AddScoped<IWorkflowRunDispatcher>(_ => dispatcher);
            if (failingNameLookup)
            {
                services.AddScoped<ISecretAssetNameReader>(_ => new FailingNameReader());
            }
        }));
        var client = host.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(_userId, _tenantId));
        response.EnsureSuccessStatusCode();
        var token = (await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static string EchoingOutput() => JsonSerializer.Serialize(new
    {
        FinalNodeId = "call",
        Succeeded = true,
        echoed = $"server saw {Secret}",
        callback = "https://cb.example.test/h?token=ZZZ#frag",
    });

    /// <summary>The last node echoes a bound secret into the run output: run detail, run list and timeline show none of it.</summary>
    [Fact]
    public async Task RunOutput_EchoingABoundSecret_IsMasked_InRunDetail_RunList_AndTimeline()
    {
        await SeedAssetAsync(_tenantId, "ApiKey", Secret, isSecret: true);
        var runId = await SeedRunAsync();
        using var client = await RunClientAsync(SecretRun("ApiKey", snapshotIsSecret: true), EchoingOutput(), failingNameLookup: false);

        var detail = await client.GetStringAsync($"/api/v1/runs/{runId}");
        Assert.DoesNotContain(Secret, detail);
        Assert.DoesNotContain("ZZZ", detail);
        using (var document = JsonDocument.Parse(detail))
        {
            Assert.False(document.RootElement.GetProperty("outputWithheld").GetBoolean());
            Assert.False(document.RootElement.GetProperty("inputWithheld").GetBoolean());
            var output = document.RootElement.GetProperty("outputPayloadJson").GetString()!;
            Assert.Contains($"server saw {Marker}", output);
            Assert.Contains("https://cb.example.test/h?[query removed]", output);
        }

        var list = await client.GetStringAsync("/api/v1/runs?pageSize=200");
        Assert.Contains(runId.ToString(), list, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Secret, list);
        using (var page = JsonDocument.Parse(list))
        {
            foreach (var item in page.RootElement.GetProperty("items").EnumerateArray())
            {
                Assert.Equal(JsonValueKind.Null, item.GetProperty("outputPayloadJson").ValueKind);
            }
        }

        var timeline = await client.GetStringAsync($"/api/v1/runs/{runId}/timeline");
        Assert.DoesNotContain(Secret, timeline);

        var step = await client.GetStringAsync($"/api/v1/runs/{runId}/steps/call?visit=1");
        Assert.DoesNotContain(Secret, step);
    }

    /// <summary>When the secret name lookup fails, the run output is withheld (null, flagged) and nothing leaks anywhere.</summary>
    [Fact]
    public async Task RunOutput_WhenTheNameLookupFails_IsWithheld()
    {
        await SeedAssetAsync(_tenantId, "ApiKey", Secret, isSecret: false);
        var runId = await SeedRunAsync();
        await ExecAsync("INSERT INTO execution.RunInputs (RunId, InputPayloadJson) VALUES (@R, @I);", ("@R", runId), ("@I", $"{{\"echo\":\"{Secret}\"}}"));
        using var client = await RunClientAsync(SecretRun("ApiKey", snapshotIsSecret: false), EchoingOutput(), failingNameLookup: true);

        var detail = await client.GetStringAsync($"/api/v1/runs/{runId}");

        Assert.DoesNotContain(Secret, detail);
        using var document = JsonDocument.Parse(detail);
        Assert.True(document.RootElement.GetProperty("outputWithheld").GetBoolean());
        Assert.True(document.RootElement.GetProperty("inputWithheld").GetBoolean());
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("inputPayloadJson").ValueKind);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("outputPayloadJson").ValueKind);
    }
}
