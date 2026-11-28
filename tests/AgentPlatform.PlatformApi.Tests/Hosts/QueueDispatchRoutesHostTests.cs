// File: QueueDispatchRoutesHostTests.cs
// The two internal queue dispatch ROUTES (build-queue-dispatch; threat note queue-dispatch.md QD-C01 to QD-C21) over HTTP on the real Platform API host: real service-token validation
// (RS256, tenant-scoped), real tenant resolution, the real service-permission check against tenancy.ServiceAccountPermissions (migration 0075), the real scope reader and store on the
// shared test database, and the real audit writer (rows are read back from audit.AuditEvents).
// Fixed tenants and users only (CLAUDE.md, owner 2026-11-28): the seeded Dev Tenant and Acme Corp and the seeded users; nothing creates a tenant or a user. Inside Dev Tenant every
// test class instance creates its own uniquely named projects, queues, workflows and runs and removes them at the end (audit rows are append-only and stay).
// Covered: add 201 and the exact replay 200 (duplicate), a replay with other content 409 QUEUE_KEY_REUSED with the row unchanged, parallel identical calls adding ONE row (barrier),
// the identical 404 for every unreachable case (other tenant's run, unknown run, three ended statuses, run without project, unknown queue, another tenant's queue, another project's
// queue, a queue the run's graph does not name for that step, a node of the other step type), the shape and content rules (422/413), exact caps at the boundary under parallel calls
// (per run and per queue backlog), self-feed and dispatch depth, a Reference held by another row (409, no item id), refusal of a user token and of service tokens without the
// permission (403, audited), the audit rows (granted, duplicate, denied reasons) and that no content, reference or batch id marker reaches any audit column, a required audit failure
// (503 and nothing added), the read route (filters, caps, never changes an item, includeContent default off, result shown, 404 scoping) and the migration facts (the two codes held only
// by agent-runner; the Runner's deny role).

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.QueueConsumer.Application;
using AgentPlatform.QueuesService.Domain.Dispatch;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using Xunit;
using MultiTenancyTenantId = AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId;
using WorkflowId = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.WorkflowId;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>Queue dispatch routes over HTTP on the real host.</summary>
[Collection(PlatformHostCollection.Name)]
public sealed class QueueDispatchRoutesHostTests : IClassFixture<QueueDispatchRoutesHostTests.HostFixture>, IAsyncLifetime
{
    /// <summary>The caps are lowered through configuration (they can only be lowered) so the boundary tests stay small.</summary>
    public sealed class HostFixture : IDisposable
    {
        /// <summary>Creates the fixture: a host with per-run cap 6 and backlog cap 8.</summary>
        public HostFixture()
        {
            Environment.SetEnvironmentVariable("QueueDispatch__MaxItemsPerRun", "6");
            Environment.SetEnvironmentVariable("QueueDispatch__MaxBacklog", "8");
            Host = new PlatformHostFactory(backgroundServices: false);
        }

        /// <summary>Gets the host.</summary>
        public PlatformHostFactory Host { get; }

        /// <inheritdoc />
        public void Dispose()
        {
            Host.Dispose();
            Environment.SetEnvironmentVariable("QueueDispatch__MaxItemsPerRun", null);
            Environment.SetEnvironmentVariable("QueueDispatch__MaxBacklog", null);
        }
    }

    private static readonly Guid DevTenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid AcmeTenant = new("11111111-1111-1111-1111-111111111112");
    private static readonly Guid Alice = new("22222222-2222-2222-2222-222222222301");

    private readonly PlatformHostFactory _host;
    private readonly string _prefix = $"QDT-{Guid.NewGuid():N}"[..16];
    private readonly DateTime _started = DateTime.UtcNow.AddSeconds(-2);
    private readonly List<Guid> _runs = new();
    private readonly List<Guid> _workflows = new();
    private Guid _projectA;
    private Guid _projectB;
    private Guid _queueA;
    private Guid _queueA2;
    private Guid _queueBacklog;
    private Guid _queueB;
    private Guid _queueAcme;
    private Guid _versionA;
    private Guid _versionNoProject;
    private Guid _versionAcme;
    private Guid _runActive;

    /// <summary>Creates the test class.</summary>
    /// <param name="fixture">The shared host.</param>
    public QueueDispatchRoutesHostTests(HostFixture fixture) => _host = fixture.Host;

    // ---------------------------------------------------------------- database helpers

    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> ScalarAsync<T>(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default! : (T)Convert.ChangeType(result, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
    }

    private async Task<Guid> NewProjectAsync(Guid tenant, string name)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());", ("@P", id), ("@T", tenant), ("@N", $"{_prefix} {name}"), ("@U", Alice));
        return id;
    }

    private async Task<Guid> NewQueueAsync(Guid tenant, Guid? project, string name)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, @P, @N);", ("@Q", id), ("@T", tenant), ("@P", project), ("@N", $"{_prefix} {name}"));
        return id;
    }

    private async Task<Guid> NewVersionAsync(Guid tenant, Guid? project, string graph)
    {
        var workflow = Guid.NewGuid();
        var version = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, 'queue dispatch test', @U, SYSUTCDATETIME(), @P);
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 1, @G, HASHBYTES('SHA2_256', @G), 'Draft', @U, SYSUTCDATETIME());",
            ("@W", workflow), ("@T", tenant), ("@N", $"{_prefix} wf {workflow:N}"), ("@U", Alice), ("@P", project), ("@V", version), ("@G", graph));
        _workflows.Add(workflow);
        return version;
    }

    private async Task<Guid> NewRunAsync(Guid tenant, Guid version, string status = "Running")
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, Status, DtfInstanceId, StartedAt) VALUES (@R, @T, @V, @S, @D, SYSUTCDATETIME());",
            ("@R", id), ("@T", tenant), ("@V", version), ("@S", status), ("@D", $"{_prefix}-{id:N}"));
        _runs.Add(id);
        return id;
    }

    /// <summary>A graph naming one Add step and one Read step per queue given (add1/read1 for the first, add2/read2 for the second, add3 for the third).</summary>
    private static string Graph(params Guid[] queues)
    {
        var nodes = new List<string>();
        for (var i = 0; i < queues.Length; i++)
        {
            nodes.Add($"{{\"nodeId\":\"add{i + 1}\",\"nodeType\":\"queue.add_item\",\"displayName\":\"Add {i + 1}\",\"properties\":{{\"QueueId\":\"{queues[i]}\",\"Content\":\"{{}}\"}}}}");
            nodes.Add($"{{\"nodeId\":\"read{i + 1}\",\"nodeType\":\"queue.read_items\",\"displayName\":\"Read {i + 1}\",\"properties\":{{\"QueueId\":\"{queues[i]}\"}}}}");
        }

        nodes.Add("{\"nodeId\":\"end\",\"nodeType\":\"terminal\",\"displayName\":\"End\",\"properties\":{}}");
        return "{\"startNodeId\":\"add1\",\"nodes\":[" + string.Join(",", nodes) + "],\"edges\":[]}";
    }

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        _projectA = await NewProjectAsync(DevTenant, "A");
        _projectB = await NewProjectAsync(DevTenant, "B");
        var acmeProject = await NewProjectAsync(AcmeTenant, "Acme");
        _queueA = await NewQueueAsync(DevTenant, _projectA, "qA");
        _queueA2 = await NewQueueAsync(DevTenant, _projectA, "qA2");
        _queueBacklog = await NewQueueAsync(DevTenant, _projectA, "qBacklog");
        _queueB = await NewQueueAsync(DevTenant, _projectB, "qB");
        _queueAcme = await NewQueueAsync(AcmeTenant, acmeProject, "qAcme");
        // Workflow A names qA (add1/read1), qA2 (add2/read2) and qBacklog (add3/read3); NOT qB. A second queue of the same project that no step names is qB's stand-in: _queueB belongs to another project.
        _versionA = await NewVersionAsync(DevTenant, _projectA, Graph(_queueA, _queueA2, _queueBacklog));
        _versionNoProject = await NewVersionAsync(DevTenant, null, Graph(_queueA));
        _versionAcme = await NewVersionAsync(AcmeTenant, acmeProject, Graph(_queueAcme));
        _runActive = await NewRunAsync(DevTenant, _versionA);
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        var ids = string.Join(",", _runs.Select(r => $"'{r}'"));
        var wf = string.Join(",", _workflows.Select(w => $"'{w}'"));
        async Task Try(string sql)
        {
            try
            {
                await ExecAsync(sql, ("@P", _prefix + "%"));
            }
            catch (SqlException)
            {
            }
        }

        await Try("UPDATE registry.Triggers SET IsEnabled = 0 WHERE WorkflowId IN (SELECT WorkflowId FROM registry.WorkflowDefinitions WHERE Name LIKE @P);");
        await Try("DELETE FROM queues.QueueItemRuns WHERE ItemId IN (SELECT i.ItemId FROM queues.QueueItems i JOIN queues.WorkQueues q ON q.QueueId = i.QueueId WHERE q.Name LIKE @P);");
        await Try("DELETE FROM queues.QueueItems WHERE QueueId IN (SELECT QueueId FROM queues.WorkQueues WHERE Name LIKE @P);");
        await Try("DELETE FROM queues.WorkQueues WHERE Name LIKE @P;");
        // Runs the consumer started (and the ones created here) go before the triggers and the versions they reference.
        await Try("DELETE FROM execution.RunOutputs WHERE RunId IN (SELECT r.RunId FROM execution.RunHistory r JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = r.WorkflowVersionId JOIN registry.WorkflowDefinitions d ON d.WorkflowId = v.WorkflowId WHERE d.Name LIKE @P);");
        await Try("DELETE FROM execution.RunInputs WHERE RunId IN (SELECT r.RunId FROM execution.RunHistory r JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = r.WorkflowVersionId JOIN registry.WorkflowDefinitions d ON d.WorkflowId = v.WorkflowId WHERE d.Name LIKE @P);");
        await Try("DELETE FROM execution.RunHistory WHERE WorkflowVersionId IN (SELECT v.WorkflowVersionId FROM registry.WorkflowVersions v JOIN registry.WorkflowDefinitions d ON d.WorkflowId = v.WorkflowId WHERE d.Name LIKE @P);");
        if (_workflows.Count > 0)
        {
            await Try($"DELETE FROM registry.Triggers WHERE WorkflowId IN ({wf});");
            await Try($"DELETE FROM registry.WorkflowPromotions WHERE WorkflowId IN ({wf});");
        }

        if (_runs.Count > 0)
        {
            await Try($"DELETE FROM execution.RunHistory WHERE RunId IN ({ids});");
        }

        if (_workflows.Count > 0)
        {
            await Try($"DELETE FROM registry.WorkflowVersions WHERE WorkflowId IN ({wf});");
            await Try($"DELETE FROM registry.WorkflowDefinitions WHERE WorkflowId IN ({wf});");
        }

        await Try("DELETE FROM projects.Projects WHERE Name LIKE @P;");
    }

    // ---------------------------------------------------------------- http helpers

    private static string Token(Guid tenant, string client = "agent-runner") => PlatformHostFactory.MintServiceToken(tenant, client);

    private async Task<HttpResponseMessage> PostAsync(string path, object body, string? token = null, WebApplicationFactoryHandle? factory = null)
    {
        var client = (factory?.Factory ?? _host).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token ?? Token(DevTenant));
        using var content = new StringContent(body is string raw ? raw : JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return await client.PostAsync(path, content);
    }

    private Task<HttpResponseMessage> AddAsync(Guid run, Guid queue, string nodeKey, object? content = null, string? reference = null, string? batch = null, string? token = null, WebApplicationFactoryHandle? factory = null)
    {
        var body = new Dictionary<string, object?> { ["queueId"] = queue, ["content"] = content ?? new { invoice = "INV-1", amount = 12.5 }, ["nodeKey"] = nodeKey };
        if (reference is not null)
        {
            body["reference"] = reference;
        }

        if (batch is not null)
        {
            body["batchId"] = batch;
        }

        return PostAsync($"/internal/v1/runs/{run}/queue-items", body, token, factory);
    }

    private Task<HttpResponseMessage> ReadAsync(Guid run, Guid queue, string nodeId, object? extra = null, string? token = null)
    {
        var body = new Dictionary<string, object?> { ["queueId"] = queue, ["nodeId"] = nodeId, ["maxItems"] = 100 };
        if (extra is not null)
        {
            foreach (var property in JsonSerializer.SerializeToElement(extra).EnumerateObject())
            {
                body[property.Name] = property.Value.Clone();
            }
        }

        return PostAsync($"/internal/v1/runs/{run}/queue-items/read", body, token);
    }

    /// <summary>A wrapper so a derived factory can be passed around without exposing the generic type in every signature.</summary>
    private sealed record WebApplicationFactoryHandle(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory);

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private Task<int> ItemCountAsync(Guid queue) => ScalarAsync<int>("SELECT COUNT(*) FROM queues.QueueItems WHERE QueueId = @Q;", ("@Q", queue));

    private Task<int> AuditAsync(string eventType, string outcome, Guid run, string? reason = null) => ScalarAsync<int>(
        "SELECT COUNT(*) FROM audit.AuditEvents WHERE RunId = @R AND EventType = @E AND Outcome = @O AND (@Reason IS NULL OR ReasonCode = @Reason);",
        ("@R", run), ("@E", eventType), ("@O", outcome), ("@Reason", reason));

    // ---------------------------------------------------------------- add: success, replay, key reuse, parallel

    /// <summary>201 with the item id, the row carries its provenance columns, and an exact replay is 200 duplicate true with the same id and no second row.</summary>
    [Fact]
    public async Task Add_Created_ThenExactReplayIsDuplicate_AndRowHasProvenance()
    {
        var first = await AddAsync(_runActive, _queueA, "add1#1", reference: "INV-1", batch: "batch-1");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var created = await JsonOfAsync(first);
        Assert.False(created.GetProperty("duplicate").GetBoolean());
        var itemId = created.GetProperty("itemId").GetGuid();

        var replay = await AddAsync(_runActive, _queueA, "add1#1", reference: "INV-1", batch: "batch-1");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var again = await JsonOfAsync(replay);
        Assert.True(again.GetProperty("duplicate").GetBoolean());
        Assert.Equal(itemId, again.GetProperty("itemId").GetGuid());
        Assert.Equal(1, await ItemCountAsync(_queueA));

        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT StatusId, Reference, BatchId, AddedByRunId, AddedByNodeKey, DispatchDepth, SpecificContent FROM queues.QueueItems WHERE ItemId = @I;", connection);
        command.Parameters.AddWithValue("@I", itemId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal((byte)1, reader.GetByte(0));
        Assert.Equal("INV-1", reader.GetString(1));
        Assert.Equal("batch-1", reader.GetString(2));
        Assert.Equal(_runActive, reader.GetGuid(3));
        Assert.Equal("add1#1", reader.GetString(4));
        Assert.Equal((byte)1, reader.GetByte(5));
        Assert.Equal("{\"invoice\":\"INV-1\",\"amount\":12.5}", reader.GetString(6));
    }

    /// <summary>The same step and iteration with other content is 409 QUEUE_KEY_REUSED and the stored row is not changed.</summary>
    [Fact]
    public async Task Add_SameKeyOtherContent_IsKeyReused_AndRowUnchanged()
    {
        Assert.Equal(HttpStatusCode.Created, (await AddAsync(_runActive, _queueA, "add1#1", new { v = 1 })).StatusCode);
        var clash = await AddAsync(_runActive, _queueA, "add1#1", new { v = 2 });
        Assert.Equal(HttpStatusCode.Conflict, clash.StatusCode);
        Assert.Equal(QueueDispatchCodes.KeyReused, (await JsonOfAsync(clash)).GetProperty("code").GetString());
        Assert.Equal("{\"v\":1}", await ScalarAsync<string>("SELECT SpecificContent FROM queues.QueueItems WHERE QueueId = @Q;", ("@Q", _queueA)));
        Assert.Equal(1, await AuditAsync(QueueDispatchAuditEventTypes.ItemAddDenied, "Denied", _runActive, QueueDispatchCodes.KeyReused));
    }

    /// <summary>Sixteen identical calls released together by a barrier add exactly one row: one 201, fifteen duplicate 200s.</summary>
    [Fact]
    public async Task Add_ParallelIdenticalCalls_AddOneRow()
    {
        var gate = new TaskCompletionSource();
        var calls = Enumerable.Range(0, 16).Select(async _ =>
        {
            await gate.Task;
            return await AddAsync(_runActive, _queueA, "add1#7", new { n = 1 }, reference: "P-1");
        }).ToList();
        gate.SetResult();
        var responses = await Task.WhenAll(calls);
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(15, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, await ItemCountAsync(_queueA));
        var ids = new HashSet<Guid>();
        foreach (var r in responses)
        {
            ids.Add((await JsonOfAsync(r)).GetProperty("itemId").GetGuid());
        }

        Assert.Single(ids);
    }

    // ---------------------------------------------------------------- scoping: one identical 404

    /// <summary>Every unreachable case is the SAME 404 (status, body, header names) as a random run id, and nothing is added.</summary>
    [Fact]
    public async Task Add_EveryUnreachableCase_IsTheIdentical404()
    {
        var completed = await NewRunAsync(DevTenant, _versionA, "Completed");
        var failed = await NewRunAsync(DevTenant, _versionA, "Failed");
        var cancelled = await NewRunAsync(DevTenant, _versionA, "Cancelled");
        var noProject = await NewRunAsync(DevTenant, _versionNoProject);
        var acmeRun = await NewRunAsync(AcmeTenant, _versionAcme);

        var baseline = await AddAsync(Guid.NewGuid(), _queueA, "add1#1");
        Assert.Equal(HttpStatusCode.NotFound, baseline.StatusCode);
        var expectedBody = await baseline.Content.ReadAsByteArrayAsync();
        var expectedHeaders = HeaderNames(baseline);

        var cases = new (string Name, Task<HttpResponseMessage> Call)[]
        {
            ("other tenant's run", AddAsync(acmeRun, _queueA, "add1#1")),
            ("completed run", AddAsync(completed, _queueA, "add1#1")),
            ("failed run", AddAsync(failed, _queueA, "add1#1")),
            ("cancelled run", AddAsync(cancelled, _queueA, "add1#1")),
            ("run with no project", AddAsync(noProject, _queueA, "add1#1")),
            ("unknown queue", AddAsync(_runActive, Guid.NewGuid(), "add1#1")),
            ("another tenant's queue", AddAsync(_runActive, _queueAcme, "add1#1")),
            ("another project's queue", AddAsync(_runActive, _queueB, "add1#1")),
            ("queue the step does not name", AddAsync(_runActive, _queueA2, "add1#1")),
            ("a node of the read type", AddAsync(_runActive, _queueA, "read1#1")),
            ("a node that is not in the graph", AddAsync(_runActive, _queueA, "ghost#1")),
        };
        foreach (var (name, call) in cases)
        {
            var response = await call;
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{name}: expected 404, got {(int)response.StatusCode}");
            Assert.True(expectedBody.SequenceEqual(await response.Content.ReadAsByteArrayAsync()), $"{name}: body differs from the random-id 404");
            Assert.True(expectedHeaders.SetEquals(HeaderNames(response)), $"{name}: headers differ from the random-id 404");
        }

        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM queues.QueueItems WHERE QueueId IN (@A, @A2, @B, @C);", ("@A", _queueA), ("@A2", _queueA2), ("@B", _queueB), ("@C", _queueAcme)));
        Assert.True(await AuditAsync(QueueDispatchAuditEventTypes.ItemAddDenied, "Denied", completed, QueueDispatchCodes.ReasonRunNotActive) == 1);
        Assert.True(await AuditAsync(QueueDispatchAuditEventTypes.ItemAddDenied, "Denied", noProject, QueueDispatchCodes.ReasonRunNoProject) == 1);
        Assert.True(await AuditAsync(QueueDispatchAuditEventTypes.ItemAddDenied, "Denied", _runActive, QueueDispatchCodes.ReasonQueueOtherProject) == 1);
        Assert.True(await AuditAsync(QueueDispatchAuditEventTypes.ItemAddDenied, "Denied", _runActive, QueueDispatchCodes.ReasonNodeNotInGraph) == 3);
        Assert.True(await AuditAsync(QueueDispatchAuditEventTypes.ItemAddDenied, "Denied", _runActive, QueueDispatchCodes.QueueNotFound) == 2);
    }

    private static HashSet<string> HeaderNames(HttpResponseMessage response) =>
        response.Headers.Select(h => h.Key).Concat(response.Content.Headers.Select(h => h.Key)).Where(n => !string.Equals(n, "Date", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- shape rules

    /// <summary>Shape and content rules: each is a fixed-code 4xx, no input is echoed, and nothing is added.</summary>
    [Fact]
    public async Task Add_ShapeAndContentRules_AreFixedCodes()
    {
        async Task<(HttpStatusCode Status, string Code, string Body)> Run(HttpResponseMessage response)
        {
            var text = await response.Content.ReadAsStringAsync();
            var code = text.Length > 0 && text[0] == '{' ? JsonDocument.Parse(text).RootElement.GetProperty("code").GetString()! : string.Empty;
            return (response.StatusCode, code, text);
        }

        var nested = string.Concat(Enumerable.Repeat("{\"a\":", 17)) + "1" + new string('}', 17);
        var cases = new (string Name, HttpResponseMessage Response, HttpStatusCode Status, string Code)[]
        {
            ("array content", await PostAsync($"/internal/v1/runs/{_runActive}/queue-items", $"{{\"queueId\":\"{_queueA}\",\"content\":[1,2],\"nodeKey\":\"add1#1\"}}"), HttpStatusCode.UnprocessableEntity, QueueDispatchCodes.ContentInvalid),
            ("scalar content", await PostAsync($"/internal/v1/runs/{_runActive}/queue-items", $"{{\"queueId\":\"{_queueA}\",\"content\":5,\"nodeKey\":\"add1#1\"}}"), HttpStatusCode.UnprocessableEntity, QueueDispatchCodes.ContentInvalid),
            ("duplicate property", await PostAsync($"/internal/v1/runs/{_runActive}/queue-items", $"{{\"queueId\":\"{_queueA}\",\"content\":{{\"a\":1,\"a\":2}},\"nodeKey\":\"add1#1\"}}"), HttpStatusCode.UnprocessableEntity, QueueDispatchCodes.ContentInvalid),
            ("content too deep", await PostAsync($"/internal/v1/runs/{_runActive}/queue-items", $"{{\"queueId\":\"{_queueA}\",\"content\":{nested},\"nodeKey\":\"add1#1\"}}"), HttpStatusCode.UnprocessableEntity, QueueDispatchCodes.ContentInvalid),
            ("content over 64 KiB", await PostAsync($"/internal/v1/runs/{_runActive}/queue-items", $"{{\"queueId\":\"{_queueA}\",\"content\":{{\"x\":\"{new string('a', 70 * 1024)}\"}},\"nodeKey\":\"add1#1\"}}"), HttpStatusCode.RequestEntityTooLarge, QueueDispatchCodes.ContentTooLarge),
            ("body over 128 KiB", await PostAsync($"/internal/v1/runs/{_runActive}/queue-items", $"{{\"queueId\":\"{_queueA}\",\"content\":{{\"x\":\"{new string('a', 200 * 1024)}\"}},\"nodeKey\":\"add1#1\"}}"), HttpStatusCode.RequestEntityTooLarge, QueueDispatchCodes.ContentTooLarge),
            ("unknown member tenantId", await PostAsync($"/internal/v1/runs/{_runActive}/queue-items", $"{{\"queueId\":\"{_queueA}\",\"content\":{{}},\"nodeKey\":\"add1#1\",\"tenantId\":\"{AcmeTenant}\"}}"), HttpStatusCode.UnprocessableEntity, QueueDispatchCodes.RequestInvalid),
            ("unknown member projectId", await PostAsync($"/internal/v1/runs/{_runActive}/queue-items", $"{{\"queueId\":\"{_queueA}\",\"content\":{{}},\"nodeKey\":\"add1#1\",\"projectId\":\"{_projectB}\"}}"), HttpStatusCode.UnprocessableEntity, QueueDispatchCodes.RequestInvalid),
            ("not JSON", await PostAsync($"/internal/v1/runs/{_runActive}/queue-items", "not json at all"), HttpStatusCode.UnprocessableEntity, QueueDispatchCodes.RequestInvalid),
            ("bad node key", await AddAsync(_runActive, _queueA, "add1 #1"), HttpStatusCode.UnprocessableEntity, QueueDispatchCodes.RequestInvalid),
            ("bidi override in reference", await AddAsync(_runActive, _queueA, "add1#1", reference: "inv‮oice"), HttpStatusCode.UnprocessableEntity, QueueDispatchCodes.RequestInvalid),
            ("zero-width in batch id", await AddAsync(_runActive, _queueA, "add1#1", batch: "ba​tch"), HttpStatusCode.UnprocessableEntity, QueueDispatchCodes.RequestInvalid),
            ("control character in reference", await AddAsync(_runActive, _queueA, "add1#1", reference: "a\u0007b"), HttpStatusCode.UnprocessableEntity, QueueDispatchCodes.RequestInvalid),
            ("reference over 400", await AddAsync(_runActive, _queueA, "add1#1", reference: new string('r', 401)), HttpStatusCode.UnprocessableEntity, QueueDispatchCodes.RequestInvalid),
            ("batch id over 100", await AddAsync(_runActive, _queueA, "add1#1", batch: new string('b', 101)), HttpStatusCode.UnprocessableEntity, QueueDispatchCodes.RequestInvalid),
        };
        foreach (var (name, response, status, code) in cases)
        {
            var (actualStatus, actualCode, body) = await Run(response);
            Assert.True(actualStatus == status, $"{name}: expected {(int)status}, got {(int)actualStatus}");
            Assert.True(actualCode == code, $"{name}: expected {code}, got {actualCode}");
            Assert.DoesNotContain("aaaaaaaa", body, StringComparison.Ordinal);
            Assert.DoesNotContain(AcmeTenant.ToString(), body, StringComparison.Ordinal);
        }

        Assert.Equal(0, await ItemCountAsync(_queueA));
    }

    // ---------------------------------------------------------------- caps, depth, reference

    /// <summary>The per-run cap (lowered to 6) is exact at the boundary under parallel calls: of 4 distinct parallel adds at 5 existing, exactly one succeeds.</summary>
    [Fact]
    public async Task Add_RunLimit_IsExactAtTheBoundary_UnderParallelCalls()
    {
        for (var i = 1; i <= 5; i++)
        {
            Assert.Equal(HttpStatusCode.Created, (await AddAsync(_runActive, _queueA, $"add1#{i}", new { i })).StatusCode);
        }

        var gate = new TaskCompletionSource();
        var calls = Enumerable.Range(6, 4).Select(async i =>
        {
            await gate.Task;
            return await AddAsync(_runActive, _queueA, $"add1#{i}", new { i });
        }).ToList();
        gate.SetResult();
        var responses = await Task.WhenAll(calls);
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        var refused = responses.Where(r => r.StatusCode != HttpStatusCode.Created).ToList();
        Assert.Equal(3, refused.Count);
        foreach (var r in refused)
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
            Assert.Equal(QueueDispatchCodes.RunLimit, (await JsonOfAsync(r)).GetProperty("code").GetString());
        }

        Assert.Equal(6, await ScalarAsync<int>("SELECT COUNT(*) FROM queues.QueueItems WHERE AddedByRunId = @R;", ("@R", _runActive)));
        // A replay of an item already added is still a duplicate at the cap (never refused by a cap).
        Assert.Equal(HttpStatusCode.OK, (await AddAsync(_runActive, _queueA, "add1#1", new { i = 1 })).StatusCode);
    }

    /// <summary>The queue backlog cap (lowered to 8) is exact at the boundary: 6 waiting items plus 4 parallel adds from one run leave exactly 8 and answer 429 to the rest.</summary>
    [Fact]
    public async Task Add_BacklogFull_IsExactAtTheBoundary_AndAnswers429()
    {
        for (var i = 0; i < 6; i++)
        {
            await ExecAsync("INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, RetryCount, CreatedAt) VALUES (NEWID(), @Q, @S, 0, N'{}', 0, SYSUTCDATETIME());", ("@Q", _queueBacklog), ("@S", i % 2 == 0 ? (byte)1 : (byte)2));
        }

        var gate = new TaskCompletionSource();
        var calls = Enumerable.Range(1, 4).Select(async i =>
        {
            await gate.Task;
            return await AddAsync(_runActive, _queueBacklog, $"add3#{i}", new { i });
        }).ToList();
        gate.SetResult();
        var responses = await Task.WhenAll(calls);
        Assert.Equal(2, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        var full = responses.Where(r => r.StatusCode == HttpStatusCode.TooManyRequests).ToList();
        Assert.Equal(2, full.Count);
        Assert.Equal(QueueDispatchCodes.BacklogFull, (await JsonOfAsync(full[0])).GetProperty("code").GetString());
        Assert.Equal(8, await ItemCountAsync(_queueBacklog));
    }

    /// <summary>Posts a bulk add of <paramref name="count"/> rows (row numbers 1..count, tiny content) for a run.</summary>
    private Task<HttpResponseMessage> BulkAsync(Guid run, Guid queue, string nodeKey, int count) =>
        PostAsync($"/internal/v1/runs/{run}/queue-items/bulk", new
        {
            queueId = queue,
            nodeKey,
            items = Enumerable.Range(1, count).Select(i => new { row = i, content = new { n = i } }).ToArray(),
            onDuplicate = "skip",
        });

    /// <summary>Puts <paramref name="count"/> waiting items straight into the backlog queue.</summary>
    private async Task SeedBacklogAsync(int count)
    {
        for (var i = 0; i < count; i++)
        {
            await ExecAsync("INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, RetryCount, CreatedAt) VALUES (NEWID(), @Q, 1, 0, N'{}', 0, SYSUTCDATETIME());", ("@Q", _queueBacklog));
        }
    }

    /// <summary>
    /// The backlog cap (lowered to 8) over BULK adds: with 5 waiting a bulk of 3 fits exactly (201, 8 in the queue); with 5 waiting a bulk of 4 is refused 429 QUEUE_BACKLOG_FULL and adds nothing;
    /// two parallel bulks of 4 from two runs with 2 waiting together exceed the cap, so exactly one wins and the queue ends at 6.
    /// </summary>
    [Fact]
    public async Task Bulk_BacklogBoundary_IsExact_AndTwoParallelBulksCannotBothWin()
    {
        await SeedBacklogAsync(5);
        var fits = await BulkAsync(await NewRunAsync(DevTenant, _versionA), _queueBacklog, "add3#1", 3);
        Assert.Equal(HttpStatusCode.Created, fits.StatusCode);
        Assert.Equal(8, await ItemCountAsync(_queueBacklog));

        await ExecAsync("DELETE FROM queues.QueueItems WHERE QueueId = @Q;", ("@Q", _queueBacklog));
        await SeedBacklogAsync(5);
        var refused = await BulkAsync(await NewRunAsync(DevTenant, _versionA), _queueBacklog, "add3#1", 4);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(QueueDispatchCodes.BacklogFull, (await JsonOfAsync(refused)).GetProperty("code").GetString());
        Assert.Equal(5, await ItemCountAsync(_queueBacklog));

        await ExecAsync("DELETE FROM queues.QueueItems WHERE QueueId = @Q;", ("@Q", _queueBacklog));
        await SeedBacklogAsync(2);
        var runOne = await NewRunAsync(DevTenant, _versionA);
        var runTwo = await NewRunAsync(DevTenant, _versionA);
        var gate = new Barrier(2);
        var responses = await Task.WhenAll(new[] { runOne, runTwo }.Select(run => Task.Run(async () =>
        {
            gate.SignalAndWait();
            return await BulkAsync(run, _queueBacklog, "add3#1", 4);
        })));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
        Assert.Equal(6, await ItemCountAsync(_queueBacklog));
    }

    /// <summary>A run started for an item of queue A may not add to A (422 QUEUE_SELF_FEED), may add to another queue of its project (depth plus one), and a run at the depth limit is refused (422 QUEUE_DISPATCH_DEPTH).</summary>
    [Fact]
    public async Task Add_SelfFeedAndDispatchDepth_AreEnforced()
    {
        var trigger = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.Triggers (TriggerId, WorkflowId, TriggerType, ConfigJson, IsEnabled) VALUES (@T, @W, 'Cron', '{\"cronExpression\":\"* * * * *\"}', 0);", ("@T", trigger), ("@W", _workflows[0]));

        async Task<Guid> PerformerRunAsync(Guid queue, byte? depth)
        {
            var run = await NewRunAsync(DevTenant, _versionA);
            var item = Guid.NewGuid();
            await ExecAsync("INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, RetryCount, CreatedAt, DispatchDepth) VALUES (@I, @Q, 3, 0, N'{}', 0, SYSUTCDATETIME(), @D);", ("@I", item), ("@Q", queue), ("@D", depth));
            await ExecAsync("INSERT INTO queues.QueueItemRuns (ItemId, Attempt, RunId, TriggerId, ClaimedAt) VALUES (@I, 1, @R, @T, SYSUTCDATETIME());", ("@I", item), ("@R", run), ("@T", trigger));
            return run;
        }

        var performer = await PerformerRunAsync(_queueA, null);
        var self = await AddAsync(performer, _queueA, "add1#1");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, self.StatusCode);
        Assert.Equal(QueueDispatchCodes.SelfFeed, (await JsonOfAsync(self)).GetProperty("code").GetString());

        var next = await AddAsync(performer, _queueA2, "add2#1");
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
        Assert.Equal((byte)1, await ScalarAsync<byte>("SELECT DispatchDepth FROM queues.QueueItems WHERE ItemId = @I;", ("@I", (await JsonOfAsync(next)).GetProperty("itemId").GetGuid())));

        var deepPerformer = await PerformerRunAsync(_queueA2, 2);
        var tooDeep = await AddAsync(deepPerformer, _queueBacklog, "add3#1");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooDeep.StatusCode);
        Assert.Equal(QueueDispatchCodes.DispatchDepth, (await JsonOfAsync(tooDeep)).GetProperty("code").GetString());

        var middle = await PerformerRunAsync(_queueA2, 1);
        var allowed = await AddAsync(middle, _queueBacklog, "add3#1");
        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
        Assert.Equal((byte)2, await ScalarAsync<byte>("SELECT DispatchDepth FROM queues.QueueItems WHERE ItemId = @I;", ("@I", (await JsonOfAsync(allowed)).GetProperty("itemId").GetGuid())));
    }

    /// <summary>A Reference held by ANOTHER row is 409 QUEUE_REFERENCE_EXISTS with no item id in the answer, and the existing row is untouched.</summary>
    [Fact]
    public async Task Add_ReferenceHeldByAnotherRow_IsConflict_WithoutAnItemId()
    {
        var other = Guid.NewGuid();
        await ExecAsync("INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, Reference, RetryCount, CreatedAt) VALUES (@I, @Q, 1, 0, N'{\"intake\":true}', N'INV-9', 0, SYSUTCDATETIME());", ("@I", other), ("@Q", _queueA));
        var response = await AddAsync(_runActive, _queueA, "add1#1", reference: "INV-9");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains(QueueDispatchCodes.ReferenceExists, text, StringComparison.Ordinal);
        Assert.DoesNotContain(other.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("itemId", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await ItemCountAsync(_queueA));
        Assert.Equal("{\"intake\":true}", await ScalarAsync<string>("SELECT SpecificContent FROM queues.QueueItems WHERE ItemId = @I;", ("@I", other)));
    }

    // ---------------------------------------------------------------- callers

    /// <summary>A user token, a service token of another account (queue-consumer, email-intake) and the Runner's token for the read route without its permission are refused with 403, and the refusal is audited.</summary>
    [Fact]
    public async Task Routes_RefuseUsersAndOtherServiceAccounts_With403_AndAudit()
    {
        var config = _host.Services.GetRequiredService<IConfiguration>();
        var key = new SymmetricSecurityKey(Convert.FromBase64String(config["Jwt:SigningKeyBase64"]!));
        var userToken = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: config["Jwt:Issuer"] ?? "https://webapi-gateway.local.agentplatform",
            audience: config["Jwt:Audience"] ?? "agentplatform-console",
            claims: new[] { new Claim("sub", Alice.ToString()), new Claim("tenant_id", DevTenant.ToString()) },
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));

        Assert.Equal(HttpStatusCode.Forbidden, (await AddAsync(_runActive, _queueA, "add1#1", token: userToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await AddAsync(_runActive, _queueA, "add1#1", token: Token(DevTenant, "queue-consumer"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await AddAsync(_runActive, _queueA, "add1#1", token: Token(DevTenant, "email-intake"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ReadAsync(_runActive, _queueA, "read1", token: Token(DevTenant, "queue-consumer"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync($"/internal/v1/runs/{_runActive}/queue-items", "{}", token: "not-a-token")).StatusCode);
        Assert.Equal(0, await ItemCountAsync(_queueA));

        for (var attempt = 0; attempt < 50 && await ScalarAsync<int>("SELECT COUNT(*) FROM audit.AuditEvents WHERE EventType = 'access.authorization.denied' AND OccurredAtUtc >= @S AND (UserId = @U OR ClientId IN ('queue-consumer', 'email-intake'));", ("@S", _started), ("@U", Alice)) < 2; attempt++)
        {
            await Task.Delay(200);
        }

        Assert.True(await ScalarAsync<int>("SELECT COUNT(*) FROM audit.AuditEvents WHERE EventType = 'access.authorization.denied' AND OccurredAtUtc >= @S AND UserId = @U;", ("@S", _started), ("@U", Alice)) >= 1, "the user refusal was not audited");
        Assert.True(await ScalarAsync<int>("SELECT COUNT(*) FROM audit.AuditEvents WHERE EventType = 'access.authorization.denied' AND OccurredAtUtc >= @S AND ClientId IN ('queue-consumer', 'email-intake');", ("@S", _started)) >= 1, "the service refusal was not audited");
    }

    // ---------------------------------------------------------------- audit

    /// <summary>The granted add, the replay and a denial each leave their audit row with typed ids and the node id, and no marker placed in the content, reference or batch id appears in ANY column of ANY audit row of the run.</summary>
    [Fact]
    public async Task Audit_RowsExist_AndHoldNoValues()
    {
        const string contentMarker = "CONTENTMARKER7731";
        const string referenceMarker = "REFMARKER7731";
        const string batchMarker = "BATCHMARKER7731";
        var created = await AddAsync(_runActive, _queueA, "add1#1", new { secret = contentMarker }, reference: referenceMarker, batch: batchMarker);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var itemId = (await JsonOfAsync(created)).GetProperty("itemId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await AddAsync(_runActive, _queueA, "add1#1", new { secret = contentMarker }, reference: referenceMarker, batch: batchMarker)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await AddAsync(_runActive, _queueA, "add1#2", new[] { contentMarker }, reference: referenceMarker, batch: batchMarker)).StatusCode);

        Assert.Equal(2, await AuditAsync(QueueDispatchAuditEventTypes.ItemAddedByRun, "Granted", _runActive));
        Assert.Equal(1, await AuditAsync(QueueDispatchAuditEventTypes.ItemAddDenied, "Denied", _runActive, QueueDispatchCodes.ContentInvalid));
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT TenantId, ProjectId, WorkflowId, NodeId, PrincipalType, ClientId, Attributes FROM audit.AuditEvents WHERE RunId = @R AND EventType = 'queues.item.added-by-run' ORDER BY Sequence;", connection);
        command.Parameters.AddWithValue("@R", _runActive);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(DevTenant, reader.GetGuid(0));
        Assert.Equal(_projectA, reader.GetGuid(1));
        Assert.Equal("add1", reader.GetString(3));
        Assert.Equal("Service", reader.GetString(4));
        Assert.Equal("agent-runner", reader.GetString(5));
        var attributes = JsonDocument.Parse(reader.GetString(6)).RootElement;
        Assert.Equal(itemId, attributes.GetProperty("itemId").GetGuid());
        Assert.Equal(_queueA, attributes.GetProperty("queueId").GetGuid());
        Assert.False(attributes.GetProperty("duplicate").GetBoolean());
        await reader.CloseAsync();

        var everything = await ScalarAsync<string>("SELECT (SELECT * FROM audit.AuditEvents WHERE RunId = @R FOR JSON PATH);", ("@R", _runActive));
        foreach (var marker in new[] { contentMarker, referenceMarker, batchMarker })
        {
            Assert.DoesNotContain(marker, everything, StringComparison.Ordinal);
            // QD-C18: no log line of the host (every category, every level) carries a content, reference or batch id value either.
            Assert.DoesNotContain(_host.Logs.Lines, line => line.Contains(marker, StringComparison.Ordinal));
        }
    }

    /// <summary>When the REQUIRED granted audit write fails the route answers 503 QUEUE_UNAVAILABLE and the item was NOT added (the insert is rolled back).</summary>
    [Fact]
    public async Task Add_WhenTheRequiredAuditWriteFails_Is503_AndNothingIsAdded()
    {
        using var failing = _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var real = services.Single(d => d.ServiceType == typeof(IAuditWriter));
            services.Remove(real);
            services.AddSingleton<AuditWriter>();
            services.AddSingleton<IAuditWriter>(sp => new FailingGrantedDispatchAuditWriter(sp.GetRequiredService<AuditWriter>()));
        }));
        var response = await AddAsync(_runActive, _queueA, "add1#1", factory: new WebApplicationFactoryHandle(failing));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(QueueDispatchCodes.Unavailable, (await JsonOfAsync(response)).GetProperty("code").GetString());
        Assert.Equal(0, await ItemCountAsync(_queueA));
        // The same call on the healthy host then adds exactly one item (the failed attempt left nothing behind that blocks it).
        Assert.Equal(HttpStatusCode.Created, (await AddAsync(_runActive, _queueA, "add1#1")).StatusCode);
        Assert.Equal(1, await ItemCountAsync(_queueA));
    }

    /// <summary>An audit writer that throws the production writer's exception for every granted dispatch event.</summary>
    private sealed class FailingGrantedDispatchAuditWriter : IAuditWriter
    {
        private readonly IAuditWriter _inner;

        /// <summary>Creates the decorator.</summary>
        /// <param name="inner">The real writer.</param>
        public FailingGrantedDispatchAuditWriter(IAuditWriter inner) => _inner = inner;

        /// <inheritdoc />
        public Task AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            if (auditEvent.Outcome == AuditOutcome.Granted && auditEvent.EventType == QueueDispatchAuditEventTypes.ItemAddedByRun)
            {
                throw new AuditWriteException(AuditWriteFailure.StoreFailure, "The audit event could not be written.", new InvalidOperationException("The audit store is unavailable (test)."));
            }

            return _inner.AppendAsync(auditEvent, cancellationToken);
        }
    }

    // ---------------------------------------------------------------- read

    /// <summary>The read route filters by status, batch and creation time, orders oldest first, omits content unless asked, shows a saved result, never changes an item, and signals hasMore.</summary>
    [Fact]
    public async Task Read_FiltersCapsAndNeverChangesAnItem()
    {
        await ExecAsync(@"
            INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, Reference, RetryCount, CreatedAt, BatchId, OutputData, ExceptionMessage)
            VALUES (NEWID(), @Q, 3, 0, N'{""n"":1}', N'one', 0, DATEADD(HOUR, -30, SYSUTCDATETIME()), N'b1', N'{""runId"":""00000000-0000-0000-0000-000000000001"",""attempt"":1,""result"":{""entry"":""E1""}}', NULL);
            INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, Reference, RetryCount, CreatedAt, BatchId, OutputData, ExceptionMessage)
            VALUES (NEWID(), @Q, 4, 0, N'{""n"":2}', N'two', 1, DATEADD(HOUR, -5, SYSUTCDATETIME()), N'b1', NULL, N'The run failed.');
            INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, Reference, RetryCount, CreatedAt, BatchId, OutputData, ExceptionMessage)
            VALUES (NEWID(), @Q, 1, 0, N'{""n"":3}', N'three', 0, DATEADD(HOUR, -1, SYSUTCDATETIME()), N'b2', NULL, NULL);", ("@Q", _queueA));
        var before = await ScalarAsync<string>("SELECT (SELECT * FROM queues.QueueItems WHERE QueueId = @Q ORDER BY ItemId FOR JSON PATH);", ("@Q", _queueA));

        var all = await JsonOfAsync(await ReadAsync(_runActive, _queueA, "read1"));
        Assert.Equal(3, all.GetProperty("count").GetInt32());
        Assert.False(all.GetProperty("hasMore").GetBoolean());
        var items = all.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(new[] { "one", "two", "three" }, items.Select(i => i.GetProperty("reference").GetString()));
        Assert.All(items, i => Assert.False(i.TryGetProperty("content", out _)));
        Assert.Equal("E1", items[0].GetProperty("result").GetProperty("entry").GetString());
        Assert.Equal("The run failed.", items[1].GetProperty("error").GetString());
        Assert.Equal("Successful", items[0].GetProperty("status").GetString());

        Assert.Equal(1, (await JsonOfAsync(await ReadAsync(_runActive, _queueA, "read1", new { status = "Failed" }))).GetProperty("count").GetInt32());
        Assert.Equal(2, (await JsonOfAsync(await ReadAsync(_runActive, _queueA, "read1", new { batchId = "b1" }))).GetProperty("count").GetInt32());
        Assert.Equal(2, (await JsonOfAsync(await ReadAsync(_runActive, _queueA, "read1", new { createdFrom = DateTime.UtcNow.AddHours(-6).ToString("O") }))).GetProperty("count").GetInt32());
        Assert.Equal(1, (await JsonOfAsync(await ReadAsync(_runActive, _queueA, "read1", new { createdFrom = DateTime.UtcNow.AddHours(-6).ToString("O"), createdTo = DateTime.UtcNow.AddHours(-2).ToString("O") }))).GetProperty("count").GetInt32());

        var withContent = await JsonOfAsync(await ReadAsync(_runActive, _queueA, "read1", new { includeContent = true, maxItems = 2 }));
        Assert.Equal(2, withContent.GetProperty("count").GetInt32());
        Assert.True(withContent.GetProperty("hasMore").GetBoolean());
        Assert.Equal(1, withContent.GetProperty("items")[0].GetProperty("content").GetProperty("n").GetInt32());

        Assert.Equal(before, await ScalarAsync<string>("SELECT (SELECT * FROM queues.QueueItems WHERE QueueId = @Q ORDER BY ItemId FOR JSON PATH);", ("@Q", _queueA)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ReadAsync(_runActive, _queueA, "read1", new { status = "Bogus" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ReadAsync(_runActive, _queueA, "read1", new { maxItems = 501 })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostAsync($"/internal/v1/runs/{_runActive}/queue-items/read", $"{{\"queueId\":\"{_queueA}\",\"nodeId\":\"read1\",\"maxItems\":5,\"tenantId\":\"{AcmeTenant}\"}}")).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await PostAsync($"/internal/v1/runs/{_runActive}/queue-items/read", $"{{\"queueId\":\"{_queueA}\",\"nodeId\":\"{new string('n', 6000)}\",\"maxItems\":5}}")).StatusCode);

        Assert.Equal(6, await AuditAsync(QueueDispatchAuditEventTypes.ItemsReadByRun, "Granted", _runActive));
        var detail = await ScalarAsync<string>("SELECT TOP 1 Attributes FROM audit.AuditEvents WHERE RunId = @R AND EventType = 'queues.items.read-by-run' AND Outcome = 'Granted' ORDER BY Sequence;", ("@R", _runActive));
        var attributes = JsonDocument.Parse(detail).RootElement;
        Assert.Equal(3, attributes.GetProperty("count").GetInt32());
        Assert.False(attributes.GetProperty("includeContent").GetBoolean());
        Assert.False(attributes.GetProperty("hasBatchFilter").GetBoolean());
        Assert.DoesNotContain("\"one\"", detail, StringComparison.Ordinal);
    }

    /// <summary>The read route has the same identical 404 for every unreachable case (and a node of the add type is one of them), and an answer over 256 KiB is refused rather than cut.</summary>
    [Fact]
    public async Task Read_UnreachableCases_Are404_AndAnOversizeAnswerIsRefused()
    {
        var completed = await NewRunAsync(DevTenant, _versionA, "Completed");
        var baseline = await ReadAsync(Guid.NewGuid(), _queueA, "read1");
        Assert.Equal(HttpStatusCode.NotFound, baseline.StatusCode);
        foreach (var call in new[]
        {
            ReadAsync(completed, _queueA, "read1"),
            ReadAsync(_runActive, _queueB, "read1"),
            ReadAsync(_runActive, _queueAcme, "read1"),
            ReadAsync(_runActive, Guid.NewGuid(), "read1"),
            ReadAsync(_runActive, _queueA, "add1"),
            ReadAsync(_runActive, _queueA2, "read1"),
            ReadAsync(_runActive, _queueA, "ghost"),
        })
        {
            var response = await call;
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(await baseline.Content.ReadAsStringAsync(), await response.Content.ReadAsStringAsync());
        }

        // 300 items of about 1.5 KiB of result each with 500 asked: about 450 KiB, over the 256 KiB answer cap.
        var big = new string('x', 1500);
        for (var i = 0; i < 300; i++)
        {
            await ExecAsync("INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, RetryCount, CreatedAt, OutputData) VALUES (NEWID(), @Q, 3, 0, N'{}', 0, SYSUTCDATETIME(), @O);",
                ("@Q", _queueA), ("@O", "{\"runId\":\"00000000-0000-0000-0000-000000000001\",\"attempt\":1,\"result\":{\"t\":\"" + big + "\"}}"));
        }

        var tooLarge = await ReadAsync(_runActive, _queueA, "read1", new { maxItems = 500 });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Equal(QueueDispatchCodes.ReadTooLarge, (await JsonOfAsync(tooLarge)).GetProperty("code").GetString());
    }

    // ---------------------------------------------------------------- migration facts

    /// <summary>The two codes are held ONLY by agent-runner (no other service account, no persona), and the Runner's deny role cannot write the queues schema.</summary>
    [Fact]
    public async Task Migration_GrantsTheCodesToTheRunnerOnly_AndDeniesRunnerWrites()
    {
        Assert.Equal(2, await ScalarAsync<int>("SELECT COUNT(*) FROM tenancy.ServicePermissions WHERE PermissionCode IN ('svc.queues.add-from-run', 'svc.queues.read-from-run');"));
        Assert.Equal(2, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM tenancy.ServiceAccountPermissions p JOIN tenancy.ServiceAccounts a ON a.ServiceAccountId = p.ServiceAccountId WHERE p.PermissionCode IN ('svc.queues.add-from-run', 'svc.queues.read-from-run') AND a.ClientId = 'agent-runner';"));
        Assert.Equal(0, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM tenancy.ServiceAccountPermissions p JOIN tenancy.ServiceAccounts a ON a.ServiceAccountId = p.ServiceAccountId WHERE p.PermissionCode IN ('svc.queues.add-from-run', 'svc.queues.read-from-run') AND a.ClientId <> 'agent-runner';"));
        var denied = await ScalarAsync<int>(@"
            SELECT COUNT(DISTINCT p.permission_name) FROM sys.database_permissions p
            WHERE p.class_desc = 'SCHEMA' AND p.major_id = SCHEMA_ID('queues') AND p.state_desc = 'DENY'
              AND p.grantee_principal_id = DATABASE_PRINCIPAL_ID('runner_restrictions') AND p.permission_name IN ('INSERT', 'UPDATE', 'DELETE');");
        Assert.Equal(3, denied);
    }
    // ---------------------------------------------------------------- the Runner's real client and executors against the real routes

    /// <summary>A handler that mints the same tenant-scoped service token the Runner's handler would, from the ambient ServiceCallScope.</summary>
    private sealed class ScopedTokenHandler : DelegatingHandler
    {
        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var tenant = ServiceCallScope.TenantId ?? throw new InvalidOperationException("no tenant scope");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", PlatformHostFactory.MintServiceToken(tenant));
            return base.SendAsync(request, cancellationToken);
        }
    }

    private NodeContext StepContext(string nodeType, string nodeId, int visit, Dictionary<string, string> properties, Guid? run = null) =>
        new(run ?? _runActive, DevTenant, nodeId, nodeType, properties, NodeVisitCount: visit, PreviousOutputPayloadJson: null, ExternalEventPayloadJson: null);

    /// <summary>The real HttpQueueDispatchClient and the Add executor over the real route: a first call adds, a replay of the same activity (same visit) is a duplicate with the same item id, the next visit adds a second item, and a refusal comes back as its stable code.</summary>
    [Fact]
    public async Task RealRunnerClient_AddsOnce_ReplaysAsDuplicate_AndMapsRefusals()
    {
        var client = new HttpQueueDispatchClient(_host.CreateDefaultClient(new ScopedTokenHandler()), NullLogger<HttpQueueDispatchClient>.Instance);
        var executor = new AddToQueueNodeExecutor(client);
        Dictionary<string, string> Props(Guid queue, string content = "{\"invoice\":\"INV-1\"}") => new() { ["QueueId"] = queue.ToString(), ["ContentResolved"] = content, ["Content"] = "{}", ["Reference"] = "REAL-1", ["BatchId"] = "real" };

        var first = await executor.ExecuteAsync(StepContext("queue.add_item", "add1", 1, Props(_queueA)), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, first.Status);
        var firstId = JsonDocument.Parse(first.OutputPayloadJson!).RootElement.GetProperty("itemId").GetGuid();
        Assert.False(JsonDocument.Parse(first.OutputPayloadJson!).RootElement.GetProperty("duplicate").GetBoolean());

        var replay = await executor.ExecuteAsync(StepContext("queue.add_item", "add1", 1, Props(_queueA)), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, replay.Status);
        Assert.True(JsonDocument.Parse(replay.OutputPayloadJson!).RootElement.GetProperty("duplicate").GetBoolean());
        Assert.Equal(firstId, JsonDocument.Parse(replay.OutputPayloadJson!).RootElement.GetProperty("itemId").GetGuid());
        Assert.Equal(1, await ItemCountAsync(_queueA));

        var second = await executor.ExecuteAsync(StepContext("queue.add_item", "add1", 2, Props(_queueA, "{\"invoice\":\"INV-2\"}")), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Failed, second.Status);
        Assert.StartsWith(QueueDispatchCodes.ReferenceExists, second.ErrorMessage, StringComparison.Ordinal); // the same Reference on a different iteration is a clash, not a duplicate
        var props2 = Props(_queueA, "{\"invoice\":\"INV-2\"}");
        props2["Reference"] = "REAL-2";
        var third = await executor.ExecuteAsync(StepContext("queue.add_item", "add1", 2, props2), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, third.Status);
        Assert.Equal(2, await ItemCountAsync(_queueA));

        var notNamed = await executor.ExecuteAsync(StepContext("queue.add_item", "add1", 3, Props(_queueA2)), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Failed, notNamed.Status);
        Assert.Equal(NodeErrorCategory.Validation, notNamed.ErrorCategory);
        Assert.StartsWith(QueueDispatchCodes.QueueNotFound, notNamed.ErrorMessage, StringComparison.Ordinal);
        var ghost = await executor.ExecuteAsync(StepContext("queue.add_item", "ghost", 1, Props(_queueA)), CancellationToken.None);
        Assert.StartsWith(QueueDispatchCodes.QueueNotFound, ghost.ErrorMessage, StringComparison.Ordinal);
        var foreignRun = await executor.ExecuteAsync(StepContext("queue.add_item", "add1", 9, Props(_queueA), Guid.NewGuid()), CancellationToken.None);
        Assert.StartsWith(QueueDispatchCodes.QueueNotFound, foreignRun.ErrorMessage, StringComparison.Ordinal);

        // Fill the run to its (lowered) cap of 6 with distinct visits, then the next is QUEUE_RUN_LIMIT, never retried.
        for (var visit = 10; visit < 14; visit++)
        {
            var props = Props(_queueA, $"{{\"n\":{visit}}}");
            props["Reference"] = $"REAL-{visit}";
            Assert.Equal(NodeExecutionStatus.Succeeded, (await executor.ExecuteAsync(StepContext("queue.add_item", "add1", visit, props), CancellationToken.None)).Status);
        }

        var limit = await executor.ExecuteAsync(StepContext("queue.add_item", "add1", 99, Props(_queueA, "{\"n\":99}")), CancellationToken.None);
        Assert.Equal(NodeErrorCategory.Validation, limit.ErrorCategory);
        Assert.StartsWith(QueueDispatchCodes.RunLimit, limit.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>A Runner that cannot reach the Platform API gets QUEUE_UNAVAILABLE as a Transient failure (the only one), with no URL, body or exception text in the message.</summary>
    [Fact]
    public async Task RealRunnerClient_AnUnreachableServer_IsTheTransientCode()
    {
        using var http = new HttpClient(new ScopedTokenHandler { InnerHandler = new HttpClientHandler() }) { BaseAddress = new Uri("http://127.0.0.1:1"), Timeout = TimeSpan.FromSeconds(5) };
        var executor = new AddToQueueNodeExecutor(new HttpQueueDispatchClient(http, NullLogger<HttpQueueDispatchClient>.Instance));
        var result = await executor.ExecuteAsync(StepContext("queue.add_item", "add1", 1, new Dictionary<string, string> { ["QueueId"] = _queueA.ToString(), ["Content"] = "{}" }), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Transient, result.ErrorCategory);
        Assert.Equal($"{QueueDispatchCodes.Unavailable}: {QueueDispatchCodes.FixedText(QueueDispatchCodes.Unavailable)}", result.ErrorMessage);
    }

    /// <summary>The real Read executor over the real route: filters by batch, returns the envelope with untrusted true, and a read never changes an item.</summary>
    [Fact]
    public async Task RealRunnerClient_ReadsItems_AndNeverChangesThem()
    {
        var client = new HttpQueueDispatchClient(_host.CreateDefaultClient(new ScopedTokenHandler()), NullLogger<HttpQueueDispatchClient>.Instance);
        var add = new AddToQueueNodeExecutor(client);
        for (var visit = 1; visit <= 3; visit++)
        {
            var props = new Dictionary<string, string> { ["QueueId"] = _queueA.ToString(), ["Content"] = $"{{\"n\":{visit}}}", ["BatchId"] = visit < 3 ? "alpha" : "beta" };
            Assert.Equal(NodeExecutionStatus.Succeeded, (await add.ExecuteAsync(StepContext("queue.add_item", "add1", visit, props), CancellationToken.None)).Status);
        }

        var before = await ScalarAsync<string>("SELECT (SELECT * FROM queues.QueueItems WHERE QueueId = @Q ORDER BY ItemId FOR JSON PATH);", ("@Q", _queueA));
        var read = new ReadQueueItemsNodeExecutor(client);
        var result = await read.ExecuteAsync(StepContext("queue.read_items", "read1", 1, new Dictionary<string, string> { ["QueueId"] = _queueA.ToString(), ["BatchId"] = "alpha", ["IncludeContent"] = "true" }), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = JsonDocument.Parse(result.OutputPayloadJson!).RootElement;
        Assert.True(output.GetProperty("untrusted").GetBoolean());
        Assert.Equal(2, output.GetProperty("count").GetInt32());
        Assert.Equal(new[] { 1, 2 }, output.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("content").GetProperty("n").GetInt32()));
        Assert.Equal(before, await ScalarAsync<string>("SELECT (SELECT * FROM queues.QueueItems WHERE QueueId = @Q ORDER BY ItemId FOR JSON PATH);", ("@Q", _queueA)));

        var tooMany = await read.ExecuteAsync(StepContext("queue.read_items", "read1", 2, new Dictionary<string, string> { ["QueueId"] = _queueA.ToString(), ["MaxItems"] = "2" }), CancellationToken.None);
        Assert.StartsWith(QueueDispatchCodes.ReadTooMany, tooMany.ErrorMessage, StringComparison.Ordinal);
        var first = await read.ExecuteAsync(StepContext("queue.read_items", "read1", 3, new Dictionary<string, string> { ["QueueId"] = _queueA.ToString(), ["MaxItems"] = "2", ["IfMoreItems"] = "takeFirst" }), CancellationToken.None);
        Assert.True(JsonDocument.Parse(first.OutputPayloadJson!).RootElement.GetProperty("truncated").GetBoolean());
    }

    // ---------------------------------------------------------------- the whole pattern over the real consumer

    /// <summary>
    /// Dispatcher, performer and summary over the real queue consumer: a dispatcher run adds three items through the route; the real consumer starts one run per item with the item
    /// as input (source run, the dispatcher's run id and the batch id come from the claimed row's columns); the finished runs complete or fail their items; a successful run's
    /// declared result lands on its item, a failed item stores none; a summary run reads everything back through the read route; and the item list API shows batch, run and result.
    /// </summary>
    [Fact]
    public async Task Pattern_DispatcherPerformerSummary_OverTheRealConsumer()
    {
        // The performer: a promoted workflow of project A with a Queue trigger on queue A (limit 3).
        var performerGraph = "{\"startNodeId\":\"start\",\"nodes\":[{\"nodeId\":\"start\",\"nodeType\":\"terminal\",\"displayName\":\"Start\",\"properties\":{}}],\"edges\":[]}";
        var performerVersion = await NewVersionAsync(DevTenant, _projectA, performerGraph);
        var performerWorkflow = _workflows[^1];
        await ExecAsync("INSERT INTO registry.WorkflowPromotions (WorkflowId, Environment, PromotedVersionId) VALUES (@W, 'Dev', @V);", ("@W", performerWorkflow), ("@V", performerVersion));
        await ExecAsync("UPDATE queues.WorkQueues SET MaxRetries = 0 WHERE QueueId = @Q;", ("@Q", _queueA)); // a failed run ends the item at once (no retry) so the test can see the Failed status
        var runner = _host.Services.GetRequiredService<ITenantScopeRunner>();
        await runner.RunAsync(new MultiTenancyTenantId(DevTenant), async () =>
        {
            using var scope = _host.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ITriggerAdminService>().CreateQueueAsync(new WorkflowId(performerWorkflow), _queueA, 3);
            return 0;
        });

        // The dispatcher (the active run of workflow A) adds three items, one per iteration.
        var itemIds = new List<Guid>();
        for (var i = 1; i <= 3; i++)
        {
            var created = await AddAsync(_runActive, _queueA, $"add1#{i}", new { invoice = $"A-{i}", amount = i * 10 }, reference: $"INV-A{i}", batch: "pattern-1");
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            itemIds.Add((await JsonOfAsync(created)).GetProperty("itemId").GetGuid());
        }

        using (var scope = _host.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<QueueConsumerCycle>().RunCycleAsync(CancellationToken.None);
        }

        // One run per item, with the item as input and the provenance from the row's columns.
        var performerRuns = new Dictionary<Guid, Guid>();
        foreach (var id in itemIds)
        {
            var runId = await ScalarAsync<Guid>("SELECT RunId FROM queues.QueueItemRuns WHERE ItemId = @I;", ("@I", id));
            performerRuns[id] = runId;
            var input = JsonDocument.Parse(await ScalarAsync<string>("SELECT InputPayloadJson FROM execution.RunInputs WHERE RunId = @R;", ("@R", runId))).RootElement;
            var item = input.GetProperty("item");
            Assert.Equal(id.ToString(), item.GetProperty("id").GetString());
            Assert.Equal("run", item.GetProperty("source").GetString());
            Assert.Equal(_runActive.ToString(), item.GetProperty("addedByRunId").GetString());
            Assert.Equal("pattern-1", item.GetProperty("batchId").GetString());
            Assert.StartsWith("A-", input.GetProperty("payload").GetProperty("invoice").GetString(), StringComparison.Ordinal);
        }

        static string Finish(string lastNodeOutput, bool succeeded = true) => JsonSerializer.Serialize(new { FinalNodeId = "end", Succeeded = succeeded, OutputSummary = "done", OutputPayloadJson = lastNodeOutput });
        async Task FinishRunAsync(Guid runId, string status, string output) => await ExecAsync(@"
            UPDATE execution.RunHistory SET Status = @S, StartedAt = COALESCE(StartedAt, SYSUTCDATETIME()), CompletedAt = COALESCE(CompletedAt, SYSUTCDATETIME()) WHERE RunId = @R AND Status NOT IN ('Completed', 'Failed', 'Cancelled');
            IF NOT EXISTS (SELECT 1 FROM execution.RunOutputs WHERE RunId = @R) INSERT INTO execution.RunOutputs (RunId, OutputPayloadJson) VALUES (@R, @O);", ("@R", runId), ("@S", status), ("@O", output));
        await FinishRunAsync(performerRuns[itemIds[0]], "Completed", Finish("{\"queueDeclared\":true,\"queueItemResult\":{\"entry\":\"E-1\",\"readBack\":\"120\"}}"));
        await FinishRunAsync(performerRuns[itemIds[1]], "Completed", Finish("{\"result\":{\"vendor\":\"agent output, not declared\"}}"));
        await FinishRunAsync(performerRuns[itemIds[2]], "Failed", Finish("{\"queueDeclared\":true,\"queueItemResult\":{\"entry\":\"never stored\"}}", succeeded: false));
        using (var scope = _host.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<QueueConsumerCycle>().RunCycleAsync(CancellationToken.None);
        }

        var outputOf = async (Guid id) => await ScalarAsync<string?>("SELECT OutputData FROM queues.QueueItems WHERE ItemId = @I;", ("@I", id));
        using (var declared = JsonDocument.Parse((await outputOf(itemIds[0]))!))
        {
            Assert.Equal("E-1", declared.RootElement.GetProperty("result").GetProperty("entry").GetString());
        }

        using (var notDeclared = JsonDocument.Parse((await outputOf(itemIds[1]))!))
        {
            Assert.False(notDeclared.RootElement.TryGetProperty("result", out _));
        }

        Assert.Equal((byte)4, await ScalarAsync<byte>("SELECT StatusId FROM queues.QueueItems WHERE ItemId = @I;", ("@I", itemIds[2])));
        // A failed run keeps no result; its OutputData only says how the attempt ended (new shape).
        using (var failedOut = JsonDocument.Parse((await outputOf(itemIds[2]))!))
        {
            Assert.Equal("Failed", failedOut.RootElement.GetProperty("outcome").GetString());
            Assert.False(failedOut.RootElement.TryGetProperty("result", out _));
        }

        // The summary: a Read queue items step of an active run reads the batch back with statuses, the failure text and the declared result.
        var summary = await JsonOfAsync(await ReadAsync(_runActive, _queueA, "read1", new { batchId = "pattern-1" }));
        var items = summary.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(3, items.Count);
        Assert.Equal(new[] { "Successful", "Successful", "Failed" }, items.Select(i => i.GetProperty("status").GetString()));
        Assert.Equal("E-1", items[0].GetProperty("result").GetProperty("entry").GetString());
        Assert.False(items[1].TryGetProperty("result", out _));
        Assert.Contains("The run failed", items[2].GetProperty("error").GetString(), StringComparison.Ordinal);

        // The item list API (a signed-in Admin) shows batch, run and result, and filters by batch.
        var config = _host.Services.GetRequiredService<IConfiguration>();
        var key = new SymmetricSecurityKey(Convert.FromBase64String(config["Jwt:SigningKeyBase64"]!));
        var userToken = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: config["Jwt:Issuer"] ?? "https://webapi-gateway.local.agentplatform",
            audience: config["Jwt:Audience"] ?? "agentplatform-console",
            claims: new[] { new Claim("sub", Alice.ToString()), new Claim("tenant_id", DevTenant.ToString()) },
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));
        var api = _host.CreateClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", userToken);
        var list = await api.GetAsync($"/api/v1/queues/{_queueA}/items?batchId=pattern-1");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var page = await JsonOfAsync(list);
        Assert.Equal(3, page.GetProperty("totalCount").GetInt32());
        var byRef = page.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("reference").GetString()!);
        Assert.Equal("pattern-1", byRef["INV-A1"].GetProperty("batchId").GetString());
        Assert.Equal(_runActive, byRef["INV-A1"].GetProperty("addedByRunId").GetGuid());
        Assert.Equal("E-1", byRef["INV-A1"].GetProperty("result").GetProperty("entry").GetString());
        Assert.True(byRef["INV-A3"].GetProperty("result").ValueKind == JsonValueKind.Null || !byRef["INV-A3"].TryGetProperty("result", out _));
        Assert.Equal(0, (await JsonOfAsync(await api.GetAsync($"/api/v1/queues/{_queueA}/items?batchId=other"))).GetProperty("totalCount").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await api.GetAsync($"/api/v1/queues/{_queueA}/items?batchId=bad%07id")).StatusCode);
    }
}
