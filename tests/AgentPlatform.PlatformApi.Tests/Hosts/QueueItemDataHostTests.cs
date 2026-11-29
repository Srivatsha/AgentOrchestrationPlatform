// File: QueueItemDataHostTests.cs
// The work queue item data features of build-queue-dispatch (owner decisions of 2026-11-28) over HTTP on the real Platform API host, the real service-token and user-token validation, the real
// scope reader, store, queue consumer cycle and audit writer on the shared test database:
//   BULK ADD  POST /internal/v1/runs/{runId}/queue-items/bulk: one transaction (all rows or none, a bad row 37 adds nothing and is named by number and rule, never by value), the per-row key
//             nodeKey/r<row>, replay returns the same ids and adds nothing, skip versus fail on a clashing reference, parallel identical calls make one set of rows, the exact 500 cap, the identical
//             404 for every unreachable case, 403 for users and other service accounts (audited), the 8 MiB body limit, one audit record per call holding counts only
//   METADATA  InputMetadata written once at add (workflow source with run, version, step, batch, row, server time, typed fields; secrets redacted; a wrong type names the field only; console source)
//   LIFECYCLE the real consumer cycle: attempts history across a retry (System error, then success), Business never retried, rejected approval, a person's cancel, OutputData shapes, approvals
//   CSV       GET /api/v1/queues/{queueId}/items/export (project gate, same 404, audited with counts, fixed file name, category filter 400) and the list's category filter
// Fixed tenants and users only (CLAUDE.md, owner 2026-11-28): the seeded Dev Tenant and Acme Corp, Alice (Admin) and Victor (Viewer, member of nothing). Inside Dev Tenant every test class instance
// creates its own uniquely named projects, queues, workflows and runs and removes them at the end (audit rows are append-only and stay).

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.PlatformApi;
using AgentPlatform.QueueConsumer.Application;
using AgentPlatform.QueuesService.Domain.Dispatch;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Xunit;
using MultiTenancyTenantId = AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId;
using WorkflowId = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.WorkflowId;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>Queue item data over HTTP and over the real consumer.</summary>
[Collection(PlatformHostCollection.Name)]
public sealed class QueueItemDataHostTests : IClassFixture<QueueItemDataHostTests.HostFixture>, IAsyncLifetime
{
    /// <summary>A host with the default (production) caps: 500 items per run.</summary>
    public sealed class HostFixture : IDisposable
    {
        /// <summary>Creates the fixture.</summary>
        public HostFixture()
        {
            Environment.SetEnvironmentVariable("QueueDispatch__MaxItemsPerRun", null);
            Environment.SetEnvironmentVariable("QueueDispatch__MaxBacklog", null);
            Host = new PlatformHostFactory(backgroundServices: false);
        }

        /// <summary>Gets the host.</summary>
        public PlatformHostFactory Host { get; }

        /// <inheritdoc />
        public void Dispose() => Host.Dispose();
    }

    private static readonly Guid DevTenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid AcmeTenant = new("11111111-1111-1111-1111-111111111112");
    private static readonly Guid Alice = new("22222222-2222-2222-2222-222222222301");
    private static readonly Guid Victor = new("22222222-2222-2222-2222-222222222305");

    private readonly PlatformHostFactory _host;
    private readonly string _prefix = $"QID-{Guid.NewGuid():N}"[..16];
    private readonly DateTime _started = DateTime.UtcNow.AddSeconds(-2);
    private readonly List<Guid> _runs = new();
    private readonly List<Guid> _workflows = new();
    private Guid _projectA;
    private Guid _projectB;
    private Guid _queueA;
    private Guid _queueA2;
    private Guid _queueB;
    private Guid _queueAcme;
    private Guid _versionA;
    private Guid _runActive;

    /// <summary>Creates the test class.</summary>
    /// <param name="fixture">The shared host.</param>
    public QueueItemDataHostTests(HostFixture fixture) => _host = fixture.Host;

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

    private async Task<Guid> NewQueueAsync(Guid tenant, Guid? project, string name, int maxRetries = 3)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name, MaxRetries) VALUES (@Q, @T, @P, @N, @R);", ("@Q", id), ("@T", tenant), ("@P", project), ("@N", $"{_prefix} {name}"), ("@R", maxRetries));
        return id;
    }

    private async Task<Guid> NewVersionAsync(Guid tenant, Guid? project, string graph)
    {
        var workflow = Guid.NewGuid();
        var version = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, 'queue item data test', @U, SYSUTCDATETIME(), @P);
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
        _queueB = await NewQueueAsync(DevTenant, _projectB, "qB");
        _queueAcme = await NewQueueAsync(AcmeTenant, acmeProject, "qAcme");
        _versionA = await NewVersionAsync(DevTenant, _projectA, Graph(_queueA, _queueA2));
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
        await Try("DELETE FROM hitl.ApprovalTasks WHERE RunId IN (SELECT r.RunId FROM execution.RunHistory r JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = r.WorkflowVersionId JOIN registry.WorkflowDefinitions d ON d.WorkflowId = v.WorkflowId WHERE d.Name LIKE @P);");
        await Try("DELETE FROM queues.QueueItemRuns WHERE ItemId IN (SELECT i.ItemId FROM queues.QueueItems i JOIN queues.WorkQueues q ON q.QueueId = i.QueueId WHERE q.Name LIKE @P);");
        await Try("DELETE FROM queues.QueueItems WHERE QueueId IN (SELECT QueueId FROM queues.WorkQueues WHERE Name LIKE @P);");
        await Try("DELETE FROM queues.WorkQueues WHERE Name LIKE @P;");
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

    private string UserToken(Guid user)
    {
        var config = _host.Services.GetRequiredService<IConfiguration>();
        var key = new SymmetricSecurityKey(Convert.FromBase64String(config["Jwt:SigningKeyBase64"]!));
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: config["Jwt:Issuer"] ?? "https://webapi-gateway.local.agentplatform",
            audience: config["Jwt:Audience"] ?? "agentplatform-console",
            claims: new[] { new Claim("sub", user.ToString()), new Claim("tenant_id", DevTenant.ToString()) },
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));
    }

    private async Task<HttpResponseMessage> PostAsync(string path, object body, string? token = null)
    {
        var client = _host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token ?? Token(DevTenant));
        using var content = new StringContent(body is string raw ? raw : JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return await client.PostAsync(path, content);
    }

    private async Task<HttpResponseMessage> GetAsync(string path, string token)
    {
        var client = _host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.GetAsync(path);
    }

    private static object[] Rows(int count, Func<int, object?>? content = null, Func<int, string?>? reference = null) =>
        Enumerable.Range(1, count).Select(i => (object)new Dictionary<string, object?>
        {
            ["row"] = i,
            ["content"] = content?.Invoke(i) ?? new { invoice = $"INV-{i}", amount = i * 10 },
            ["reference"] = reference?.Invoke(i),
        }).ToArray();

    private Task<HttpResponseMessage> BulkAsync(Guid run, Guid queue, string nodeKey, IEnumerable<object> rows, string onDuplicate = "skip", string? batch = null, object? reportingFields = null, string? token = null)
    {
        var body = new Dictionary<string, object?> { ["queueId"] = queue, ["nodeKey"] = nodeKey, ["items"] = rows, ["onDuplicate"] = onDuplicate };
        if (batch is not null)
        {
            body["batchId"] = batch;
        }

        if (reportingFields is not null)
        {
            body["reportingFields"] = reportingFields;
        }

        return PostAsync($"/internal/v1/runs/{run}/queue-items/bulk", body, token);
    }

    private Task<HttpResponseMessage> AddAsync(Guid run, Guid queue, string nodeKey, object? content = null, string? reference = null, object? fields = null)
    {
        var body = new Dictionary<string, object?> { ["queueId"] = queue, ["content"] = content ?? new { invoice = "INV-1" }, ["nodeKey"] = nodeKey };
        if (reference is not null)
        {
            body["reference"] = reference;
        }

        if (fields is not null)
        {
            body["fields"] = fields;
        }

        return PostAsync($"/internal/v1/runs/{run}/queue-items", body);
    }

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private Task<int> ItemCountAsync(Guid queue) => ScalarAsync<int>("SELECT COUNT(*) FROM queues.QueueItems WHERE QueueId = @Q;", ("@Q", queue));

    private Task<int> AuditAsync(string eventType, string outcome, Guid run, string? reason = null) => ScalarAsync<int>(
        "SELECT COUNT(*) FROM audit.AuditEvents WHERE RunId = @R AND EventType = @E AND Outcome = @O AND (@Reason IS NULL OR ReasonCode = @Reason);",
        ("@R", run), ("@E", eventType), ("@O", outcome), ("@Reason", reason));

    // ---------------------------------------------------------------- bulk add

    /// <summary>201 with added, skipped, duplicate and the item ids in row order; each row is keyed nodeKey/r&lt;row&gt; and carries its InputMetadata (workflow source, run, version, step, batch, row, server time, merged typed fields); an exact replay is 200, duplicate true, the SAME ids and nothing new.</summary>
    [Fact]
    public async Task Bulk_Created_WithMetadata_ThenExactReplayAddsNothing()
    {
        var shared = new object[] { new { name = "region", type = "text", value = "EMEA" }, new { name = "priority", type = "number", value = 1 } };
        var rows = Rows(5).Select((r, i) => i == 2
            ? (object)new Dictionary<string, object?> { ["row"] = 3, ["content"] = new { n = 3 }, ["fields"] = new object[] { new { name = "priority", type = "number", value = 9 }, new { name = "due", type = "date", value = "2026-12-01" } } }
            : r).ToArray();
        var before = DateTime.UtcNow.AddSeconds(-5);
        var first = await BulkAsync(_runActive, _queueA, "add1#1", rows, batch: "batch-1", reportingFields: shared);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var created = await JsonOfAsync(first);
        Assert.Equal(5, created.GetProperty("added").GetInt32());
        Assert.Equal(0, created.GetProperty("skipped").GetInt32());
        Assert.False(created.GetProperty("duplicate").GetBoolean());
        var ids = created.GetProperty("itemIds").EnumerateArray().Select(e => e.GetGuid()).ToList();
        Assert.Equal(5, ids.Count);
        Assert.Equal(5, await ItemCountAsync(_queueA));

        // Row order: the third id is the row whose key ends /r3.
        Assert.Equal(ids[2], await ScalarAsync<Guid>("SELECT ItemId FROM queues.QueueItems WHERE QueueId = @Q AND AddedByNodeKey = 'add1#1/r3';", ("@Q", _queueA)));
        var meta = JsonDocument.Parse(await ScalarAsync<string>("SELECT InputMetadata FROM queues.QueueItems WHERE ItemId = @I;", ("@I", ids[2]))).RootElement;
        Assert.Equal(1, meta.GetProperty("v").GetInt32());
        Assert.Equal("workflow", meta.GetProperty("source").GetString());
        Assert.Equal(_runActive, meta.GetProperty("runId").GetGuid());
        Assert.Equal(_versionA, meta.GetProperty("workflowVersionId").GetGuid());
        Assert.Equal("add1", meta.GetProperty("step").GetString());
        Assert.Equal("batch-1", meta.GetProperty("batch").GetString());
        Assert.Equal(3, meta.GetProperty("row").GetInt32());
        Assert.True(DateTime.Parse(meta.GetProperty("addedAt").GetString()!, null, System.Globalization.DateTimeStyles.AdjustToUniversal) >= before);
        var fields = meta.GetProperty("fields");
        Assert.Equal("EMEA", fields.GetProperty("region").GetString());
        Assert.Equal(9, fields.GetProperty("priority").GetInt32());   // the row's own field wins over the shared one
        Assert.Equal("2026-12-01", fields.GetProperty("due").GetString());
        var other = JsonDocument.Parse(await ScalarAsync<string>("SELECT InputMetadata FROM queues.QueueItems WHERE ItemId = @I;", ("@I", ids[0]))).RootElement;
        Assert.Equal(1, other.GetProperty("fields").GetProperty("priority").GetInt32());

        var replay = await BulkAsync(_runActive, _queueA, "add1#1", rows, batch: "batch-1", reportingFields: shared);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var again = await JsonOfAsync(replay);
        Assert.True(again.GetProperty("duplicate").GetBoolean());
        Assert.Equal(5, again.GetProperty("added").GetInt32());
        Assert.Equal(ids, again.GetProperty("itemIds").EnumerateArray().Select(e => e.GetGuid()).ToList());
        Assert.Equal(5, await ItemCountAsync(_queueA));

        // A later visit of the same step is its own set of rows.
        Assert.Equal(HttpStatusCode.Created, (await BulkAsync(_runActive, _queueA, "add1#2", Rows(2), batch: "batch-1")).StatusCode);
        Assert.Equal(7, await ItemCountAsync(_queueA));
    }

    /// <summary>One bad row (row 37) refuses the whole call: 422 naming the row number and the rule, never the value, and NOTHING is added; so do a bad reference, a wrong field type (the field is named, never the value), a repeated row number and the other shape errors.</summary>
    [Fact]
    public async Task Bulk_AllOrNothing_AndRefusalsNameRowAndRuleNeverTheValue()
    {
        const string marker = "BADVALUE-MARKER-9917";
        var rows = Rows(40, content: i => i == 37 ? new[] { marker } : new { n = i });
        var bad = await BulkAsync(_runActive, _queueA, "add1#1", rows);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        var text = await bad.Content.ReadAsStringAsync();
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal("QUEUE_ROW_INVALID", body.GetProperty("code").GetString());
        Assert.Equal(37, body.GetProperty("row").GetInt32());
        Assert.Equal("content", body.GetProperty("rule").GetString());
        Assert.DoesNotContain(marker, text, StringComparison.Ordinal);
        Assert.Equal(0, await ItemCountAsync(_queueA));

        var badField = await BulkAsync(_runActive, _queueA, "add1#1", Rows(3).Select((r, i) => i == 1
            ? (object)new Dictionary<string, object?> { ["row"] = 2, ["content"] = new { n = 2 }, ["fields"] = new object[] { new { name = "amount", type = "number", value = marker } } }
            : r).ToArray());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badField.StatusCode);
        var fieldText = await badField.Content.ReadAsStringAsync();
        var fieldBody = JsonDocument.Parse(fieldText).RootElement;
        Assert.Equal("QUEUE_FIELD_INVALID", fieldBody.GetProperty("code").GetString());
        Assert.Equal(2, fieldBody.GetProperty("row").GetInt32());
        Assert.Equal("amount", fieldBody.GetProperty("field").GetString());
        Assert.DoesNotContain(marker, fieldText, StringComparison.Ordinal);

        var badReference = await BulkAsync(_runActive, _queueA, "add1#1", Rows(3, reference: i => i == 2 ? "bad\u0007ref" : $"R-{i}"));
        Assert.Equal("reference", (await JsonOfAsync(badReference)).GetProperty("rule").GetString());
        var repeatedRow = await BulkAsync(_runActive, _queueA, "add1#1", new object[] { new { row = 1, content = new { a = 1 } }, new { row = 1, content = new { a = 2 } } });
        Assert.Equal("row", (await JsonOfAsync(repeatedRow)).GetProperty("rule").GetString());
        var tooBig = await BulkAsync(_runActive, _queueA, "add1#1", new object[] { new { row = 1, content = new { t = new string('x', 70 * 1024) } } });
        Assert.Equal("content_too_large", (await JsonOfAsync(tooBig)).GetProperty("rule").GetString());
        var tooMany = await BulkAsync(_runActive, _queueA, "add1#1", Rows(501));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMany.StatusCode);
        Assert.Equal("too_many_rows", (await JsonOfAsync(tooMany)).GetProperty("rule").GetString());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await BulkAsync(_runActive, _queueA, "add1#1", Array.Empty<object>())).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await BulkAsync(_runActive, _queueA, "add1#1", Rows(2), onDuplicate: "ignore")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostAsync($"/internal/v1/runs/{_runActive}/queue-items/bulk", new { queueId = _queueA, nodeKey = "add1#1", items = Rows(1), tenantId = DevTenant })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await BulkAsync(_runActive, _queueA, "add1#1", new object[] { new { row = 1, content = new { a = 1 }, bogus = true } })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await BulkAsync(_runActive, _queueA, "add1#" + new string('9', 300), Rows(1))).StatusCode);
        Assert.Equal(0, await ItemCountAsync(_queueA));
        Assert.True(await AuditAsync(QueueDispatchAuditEventTypes.ItemAddDenied, "Denied", _runActive, QueueDispatchCodes.RowInvalid) >= 1);
    }

    /// <summary>A body over 8 MiB is 413 before any parsing and adds nothing.</summary>
    [Fact]
    public async Task Bulk_BodyOverTheLimit_Is413()
    {
        var rows = Rows(130, content: i => new { t = new string('x', 64 * 1024) });   // about 8.5 MiB
        var response = await BulkAsync(_runActive, _queueA, "add1#1", rows);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(0, await ItemCountAsync(_queueA));
    }

    /// <summary>skip drops a row whose reference clashes (with an item already in the queue, or with an earlier row of the call) and counts it; fail refuses the whole call 409 and adds nothing; a replay of a call with skipped rows keeps them skipped.</summary>
    [Fact]
    public async Task Bulk_DuplicateReference_SkipVersusFail_AndSkippedRowsStaySkipped()
    {
        Assert.Equal(HttpStatusCode.Created, (await AddAsync(_runActive, _queueA, "add1#1", reference: "EXISTING")).StatusCode);
        var refs = new[] { "A", "EXISTING", "A", "B" };
        var rows = Rows(4, reference: i => refs[i - 1]);

        var failed = await BulkAsync(_runActive, _queueA, "add1#2", rows, onDuplicate: "fail");
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        Assert.Equal("QUEUE_REFERENCE_EXISTS", (await JsonOfAsync(failed)).GetProperty("code").GetString());
        Assert.Equal(1, await ItemCountAsync(_queueA));

        var skipped = await BulkAsync(_runActive, _queueA, "add1#2", rows, onDuplicate: "skip");
        Assert.Equal(HttpStatusCode.Created, skipped.StatusCode);
        var result = await JsonOfAsync(skipped);
        Assert.Equal(2, result.GetProperty("added").GetInt32());
        Assert.Equal(2, result.GetProperty("skipped").GetInt32());
        var ids = result.GetProperty("itemIds").EnumerateArray().Select(e => e.GetGuid()).ToList();
        Assert.Equal(2, ids.Count);
        Assert.Equal(3, await ItemCountAsync(_queueA));
        Assert.Equal(new[] { "A", "B" }, (await ScalarAsync<string>("SELECT STRING_AGG(Reference, ',') WITHIN GROUP (ORDER BY AddedByNodeKey) FROM queues.QueueItems WHERE QueueId = @Q AND AddedByNodeKey LIKE 'add1#2/r%';", ("@Q", _queueA))).Split(','));

        var replay = await BulkAsync(_runActive, _queueA, "add1#2", rows, onDuplicate: "skip");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var again = await JsonOfAsync(replay);
        Assert.True(again.GetProperty("duplicate").GetBoolean());
        Assert.Equal(2, again.GetProperty("skipped").GetInt32());
        Assert.Equal(ids, again.GetProperty("itemIds").EnumerateArray().Select(e => e.GetGuid()).ToList());
        Assert.Equal(3, await ItemCountAsync(_queueA));

        // An all-skipped call is still one granted audit record; an all-clash call in fail mode adds nothing.
        var allSkipped = await BulkAsync(_runActive, _queueA, "add1#3", new object[] { new { row = 1, content = new { a = 1 }, reference = "EXISTING" } });
        Assert.Equal(HttpStatusCode.Created, allSkipped.StatusCode);
        var none = await JsonOfAsync(allSkipped);
        Assert.Equal(0, none.GetProperty("added").GetInt32());
        Assert.Equal(1, none.GetProperty("skipped").GetInt32());
        Assert.Empty(none.GetProperty("itemIds").EnumerateArray());
    }

    /// <summary>The same key with other content is 409 QUEUE_KEY_REUSED and nothing changes.</summary>
    [Fact]
    public async Task Bulk_SameKeyOtherContent_IsKeyReused()
    {
        Assert.Equal(HttpStatusCode.Created, (await BulkAsync(_runActive, _queueA, "add1#1", Rows(3))).StatusCode);
        var clash = await BulkAsync(_runActive, _queueA, "add1#1", Rows(3, content: i => new { other = i }));
        Assert.Equal(HttpStatusCode.Conflict, clash.StatusCode);
        Assert.Equal("QUEUE_KEY_REUSED", (await JsonOfAsync(clash)).GetProperty("code").GetString());
        Assert.Equal(3, await ItemCountAsync(_queueA));
        Assert.Equal(3, await ScalarAsync<int>("SELECT COUNT(*) FROM queues.QueueItems WHERE QueueId = @Q AND SpecificContent LIKE '%invoice%';", ("@Q", _queueA)));
    }

    /// <summary>Parallel identical calls (released together) produce ONE set of rows: exactly one 201, the others 200 duplicate, all answering the same ids.</summary>
    [Fact]
    public async Task Bulk_ParallelIdenticalCalls_ProduceOneSetOfRows()
    {
        const int callers = 5;
        var gate = new Barrier(callers);
        var rows = Rows(20);
        var responses = await Task.WhenAll(Enumerable.Range(0, callers).Select(_ => Task.Run(async () =>
        {
            gate.SignalAndWait();
            return await BulkAsync(_runActive, _queueA, "add1#1", rows);
        })));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(callers - 1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        var idSets = new List<string>();
        foreach (var response in responses)
        {
            idSets.Add(string.Join(",", (await JsonOfAsync(response)).GetProperty("itemIds").EnumerateArray().Select(e => e.GetGuid())));
        }

        Assert.Single(idSets.Distinct());
        Assert.Equal(20, await ItemCountAsync(_queueA));
    }

    /// <summary>The per-run cap of 500 is exact across bulk and single adds: 400 + 100 fit, one more row (bulk or single) is QUEUE_RUN_LIMIT and adds nothing; rows already added replay without a cap check.</summary>
    [Fact]
    public async Task Bulk_PerRunCap_IsExact()
    {
        Assert.Equal(HttpStatusCode.Created, (await BulkAsync(_runActive, _queueA, "add1#1", Rows(400))).StatusCode);
        var over = await BulkAsync(_runActive, _queueA2, "add2#1", Rows(101));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, over.StatusCode);
        Assert.Equal("QUEUE_RUN_LIMIT", (await JsonOfAsync(over)).GetProperty("code").GetString());
        Assert.Equal(0, await ItemCountAsync(_queueA2));
        Assert.Equal(HttpStatusCode.Created, (await BulkAsync(_runActive, _queueA2, "add2#1", Rows(100))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await BulkAsync(_runActive, _queueA2, "add2#2", Rows(1))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await AddAsync(_runActive, _queueA2, "add2#3")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await BulkAsync(_runActive, _queueA2, "add2#1", Rows(100))).StatusCode);
        Assert.Equal(500, await ScalarAsync<int>("SELECT COUNT(*) FROM queues.QueueItems WHERE AddedByRunId = @R;", ("@R", _runActive)));
    }

    /// <summary>An audit writer that throws the production writer's exception for the granted bulk-add event only.</summary>
    private sealed class FailingBulkAuditWriter : IAuditWriter
    {
        private readonly IAuditWriter _inner;

        /// <summary>Creates the decorator.</summary>
        /// <param name="inner">The real writer.</param>
        public FailingBulkAuditWriter(IAuditWriter inner) => _inner = inner;

        /// <inheritdoc />
        public Task AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            if (auditEvent.Outcome == AuditOutcome.Granted && auditEvent.EventType == QueueDispatchAuditEventTypes.ItemsBulkAddedByRun)
            {
                throw new AuditWriteException(AuditWriteFailure.StoreFailure, "The audit event could not be written.", new InvalidOperationException("The audit store is unavailable (test)."));
            }

            return _inner.AppendAsync(auditEvent, cancellationToken);
        }
    }

    /// <summary>When the REQUIRED granted bulk audit write fails the route answers 503 QUEUE_UNAVAILABLE and ZERO rows were added (rolled back); the identical call sent again on a healthy host then succeeds 201 with every row (replay after a rollback).</summary>
    [Fact]
    public async Task Bulk_WhenTheRequiredAuditWriteFails_Is503_ZeroRows_AndTheSameCallThenSucceeds()
    {
        var rows = Rows(7, reference: i => $"RB-{i}");
        using var failing = _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var real = services.Single(d => d.ServiceType == typeof(IAuditWriter));
            services.Remove(real);
            services.AddSingleton<AuditWriter>();
            services.AddSingleton<IAuditWriter>(sp => new FailingBulkAuditWriter(sp.GetRequiredService<AuditWriter>()));
        }));
        var client = failing.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(DevTenant));
        var body = new Dictionary<string, object?> { ["queueId"] = _queueA, ["nodeKey"] = "add1#1", ["items"] = rows, ["onDuplicate"] = "skip" };
        using (var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"))
        {
            var refused = await client.PostAsync($"/internal/v1/runs/{_runActive}/queue-items/bulk", content);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            Assert.Equal(QueueDispatchCodes.Unavailable, (await JsonOfAsync(refused)).GetProperty("code").GetString());
        }

        Assert.Equal(0, await ItemCountAsync(_queueA));
        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM queues.QueueItems WHERE AddedByRunId = @R;", ("@R", _runActive)));

        var again = await BulkAsync(_runActive, _queueA, "add1#1", rows);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        var created = await JsonOfAsync(again);
        Assert.Equal(7, created.GetProperty("added").GetInt32());
        Assert.False(created.GetProperty("duplicate").GetBoolean());
        Assert.Equal(7, await ItemCountAsync(_queueA));
    }

    /// <summary>A bulk of 10 and a single add of 1 race (released together) with the run already at 490 of 500: together they would be 501, so exactly one succeeds and the run never holds more than 500.</summary>
    [Fact]
    public async Task Bulk_AndSingleAdd_RacingAtThePerRunCap_NeverExceed500()
    {
        Assert.Equal(HttpStatusCode.Created, (await BulkAsync(_runActive, _queueA, "add1#1", Rows(490))).StatusCode);
        var gate = new Barrier(2);
        var bulk = Task.Run(async () =>
        {
            gate.SignalAndWait();
            return await BulkAsync(_runActive, _queueA2, "add2#1", Rows(10));
        });
        var single = Task.Run(async () =>
        {
            gate.SignalAndWait();
            return await AddAsync(_runActive, _queueA2, "add2#2");
        });
        var responses = await Task.WhenAll(bulk, single);
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity));
        var total = await ScalarAsync<int>("SELECT COUNT(*) FROM queues.QueueItems WHERE AddedByRunId = @R;", ("@R", _runActive));
        Assert.Contains(total, new[] { 491, 500 });
    }

    /// <summary>Parallel identical bulk calls that SKIP a repeated reference produce one set of rows: one 201, the rest 200 duplicate, the same ids, the same skipped count, and the clashing row exists once.</summary>
    [Fact]
    public async Task Bulk_ParallelIdenticalCalls_WithSkippedRows_ProduceOneSetOfRows()
    {
        const int callers = 5;
        var refs = new[] { "S-A", "S-B", "S-A", "S-C", "S-B" };
        var rows = Rows(5, reference: i => refs[i - 1]);
        var gate = new Barrier(callers);
        var responses = await Task.WhenAll(Enumerable.Range(0, callers).Select(_ => Task.Run(async () =>
        {
            gate.SignalAndWait();
            return await BulkAsync(_runActive, _queueA, "add1#1", rows, onDuplicate: "skip");
        })));
        Assert.All(responses, r => Assert.True((int)r.StatusCode < 500, "a parallel identical bulk call must never be a server error"));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(callers - 1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        var idSets = new List<string>();
        foreach (var response in responses)
        {
            var json = await JsonOfAsync(response);
            Assert.Equal(3, json.GetProperty("added").GetInt32());
            Assert.Equal(2, json.GetProperty("skipped").GetInt32());
            idSets.Add(string.Join(",", json.GetProperty("itemIds").EnumerateArray().Select(e => e.GetGuid())));
        }

        Assert.Single(idSets.Distinct());
        Assert.Equal(3, await ItemCountAsync(_queueA));
        Assert.Equal(3, await ScalarAsync<int>("SELECT COUNT(DISTINCT Reference) FROM queues.QueueItems WHERE QueueId = @Q;", ("@Q", _queueA)));
    }

    /// <summary>Parallel bulks with different node keys and overlapping references: under skip every call succeeds and each reference exists exactly once; under fail exactly one call wins and the others are 409 QUEUE_REFERENCE_EXISTS adding nothing. Never a 500, never a duplicate row.</summary>
    [Fact]
    public async Task Bulk_ParallelCallsWithOverlappingReferences_OneWinnerPerReference_UnderSkipAndFail()
    {
        const int callers = 4;
        object[] RowsFor(int caller) => new object[]
        {
            new { row = 1, content = new { c = caller }, reference = "OVL-COMMON" },
            new { row = 2, content = new { c = caller }, reference = $"OVL-{caller}-A" },
            new { row = 3, content = new { c = caller }, reference = $"OVL-{caller}-B" },
        };

        var gate = new Barrier(callers);
        var skipping = await Task.WhenAll(Enumerable.Range(0, callers).Select(caller => Task.Run(async () =>
        {
            gate.SignalAndWait();
            return await BulkAsync(_runActive, _queueA, $"add1#{caller + 1}", RowsFor(caller), onDuplicate: "skip");
        })));
        Assert.All(skipping, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(1 + (callers * 2), await ItemCountAsync(_queueA));
        Assert.Equal(1 + (callers * 2), await ScalarAsync<int>("SELECT COUNT(DISTINCT Reference) FROM queues.QueueItems WHERE QueueId = @Q;", ("@Q", _queueA)));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM queues.QueueItems WHERE QueueId = @Q AND Reference = 'OVL-COMMON';", ("@Q", _queueA)));
        var totalSkipped = 0;
        foreach (var response in skipping)
        {
            totalSkipped += (await JsonOfAsync(response)).GetProperty("skipped").GetInt32();
        }

        Assert.Equal(callers - 1, totalSkipped);

        var failGate = new Barrier(callers);
        var failing = await Task.WhenAll(Enumerable.Range(0, callers).Select(caller => Task.Run(async () =>
        {
            failGate.SignalAndWait();
            return await BulkAsync(_runActive, _queueA2, $"add2#{caller + 1}", RowsFor(caller), onDuplicate: "fail");
        })));
        Assert.All(failing, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.Conflict, $"unexpected {(int)r.StatusCode}"));
        Assert.Equal(1, failing.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(3, await ItemCountAsync(_queueA2));
        Assert.Equal(3, await ScalarAsync<int>("SELECT COUNT(DISTINCT Reference) FROM queues.QueueItems WHERE QueueId = @Q;", ("@Q", _queueA2)));
    }

    /// <summary>Every unreachable case is the same empty 404 and adds nothing: another tenant's run, an unknown run, ended runs, a queue of another project, another tenant's queue, a queue the step does not name, and a step of the read type.</summary>
    [Fact]
    public async Task Bulk_UnreachableCases_AreOneIdentical404()
    {
        var completed = await NewRunAsync(DevTenant, _versionA, "Completed");
        var acmeVersion = await NewVersionAsync(AcmeTenant, await ScalarAsync<Guid>("SELECT ProjectId FROM queues.WorkQueues WHERE QueueId = @Q;", ("@Q", _queueAcme)), Graph(_queueAcme));
        var acmeRun = await NewRunAsync(AcmeTenant, acmeVersion);
        var responses = new[]
        {
            await BulkAsync(_runActive, _queueB, "add1#1", Rows(1)),            // queue of another project
            await BulkAsync(_runActive, _queueAcme, "add1#1", Rows(1)),         // another tenant's queue
            await BulkAsync(_runActive, Guid.NewGuid(), "add1#1", Rows(1)),     // unknown queue
            await BulkAsync(_runActive, _queueA2, "add1#1", Rows(1)),           // queue that add1 does not name
            await BulkAsync(_runActive, _queueA, "read1#1", Rows(1)),           // a read step
            await BulkAsync(_runActive, _queueA, "nope#1", Rows(1)),            // not in the graph
            await BulkAsync(completed, _queueA, "add1#1", Rows(1)),             // ended run
            await BulkAsync(Guid.NewGuid(), _queueA, "add1#1", Rows(1)),        // unknown run
            await BulkAsync(acmeRun, _queueAcme, "add1#1", Rows(1)),            // another tenant's run, Dev token
        };
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        var bodies = new List<string>();
        foreach (var response in responses)
        {
            bodies.Add(await response.Content.ReadAsStringAsync());
        }

        Assert.Single(bodies.Distinct());
        Assert.Equal(0, await ItemCountAsync(_queueA) + await ItemCountAsync(_queueA2) + await ItemCountAsync(_queueB) + await ItemCountAsync(_queueAcme));
        Assert.True(await AuditAsync(QueueDispatchAuditEventTypes.ItemAddDenied, "Denied", _runActive, QueueDispatchCodes.ReasonNodeNotInGraph) >= 3);
    }

    /// <summary>A user token and the tokens of other service accounts are refused 403, nothing is added, and the refusal is audited.</summary>
    [Fact]
    public async Task Bulk_RefusesUsersAndOtherServiceAccounts_AndAudits()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await BulkAsync(_runActive, _queueA, "add1#1", Rows(2), token: UserToken(Alice))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await BulkAsync(_runActive, _queueA, "add1#1", Rows(2), token: Token(DevTenant, "queue-consumer"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await BulkAsync(_runActive, _queueA, "add1#1", Rows(2), token: Token(DevTenant, "email-intake"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync($"/internal/v1/runs/{_runActive}/queue-items/bulk", "{}", token: "not-a-token")).StatusCode);
        Assert.Equal(0, await ItemCountAsync(_queueA));
        for (var attempt = 0; attempt < 50 && await ScalarAsync<int>("SELECT COUNT(*) FROM audit.AuditEvents WHERE EventType = 'access.authorization.denied' AND OccurredAtUtc >= @S AND (UserId = @U OR ClientId IN ('queue-consumer', 'email-intake'));", ("@S", _started), ("@U", Alice)) < 2; attempt++)
        {
            await Task.Delay(200);
        }

        Assert.True(await ScalarAsync<int>("SELECT COUNT(*) FROM audit.AuditEvents WHERE EventType = 'access.authorization.denied' AND OccurredAtUtc >= @S AND UserId = @U;", ("@S", _started), ("@U", Alice)) >= 1, "the user refusal was not audited");
        Assert.True(await ScalarAsync<int>("SELECT COUNT(*) FROM audit.AuditEvents WHERE EventType = 'access.authorization.denied' AND OccurredAtUtc >= @S AND ClientId IN ('queue-consumer', 'email-intake');", ("@S", _started)) >= 1, "the service refusal was not audited");
    }

    /// <summary>One audit record per bulk call (counts only), one for the replay, and no value placed in a content, reference, batch or field appears in any audit column or log line.</summary>
    [Fact]
    public async Task Bulk_AuditHoldsCountsOnly()
    {
        const string contentMarker = "BULKCONTENT7731";
        const string referenceMarker = "BULKREF7731";
        const string batchMarker = "BULKBATCH7731";
        const string fieldMarker = "BULKFIELD7731";
        var rows = Rows(3, content: i => new { secret = contentMarker + i }, reference: i => referenceMarker + i);
        var fields = new object[] { new { name = "note", type = "text", value = fieldMarker } };
        Assert.Equal(HttpStatusCode.Created, (await BulkAsync(_runActive, _queueA, "add1#1", rows, batch: batchMarker, reportingFields: fields)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await BulkAsync(_runActive, _queueA, "add1#1", rows, batch: batchMarker, reportingFields: fields)).StatusCode);

        Assert.Equal(2, await AuditAsync(QueueDispatchAuditEventTypes.ItemsBulkAddedByRun, "Granted", _runActive));
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT TenantId, ProjectId, WorkflowId, NodeId, PrincipalType, ClientId, Attributes FROM audit.AuditEvents WHERE RunId = @R AND EventType = 'queues.items.bulk-added-by-run' ORDER BY Sequence;", connection);
        command.Parameters.AddWithValue("@R", _runActive);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(DevTenant, reader.GetGuid(0));
        Assert.Equal(_projectA, reader.GetGuid(1));
        Assert.Equal("add1", reader.GetString(3));
        Assert.Equal("Service", reader.GetString(4));
        Assert.Equal("agent-runner", reader.GetString(5));
        var attributes = JsonDocument.Parse(reader.GetString(6)).RootElement;
        Assert.Equal(_queueA, attributes.GetProperty("queueId").GetGuid());
        Assert.Equal(3, attributes.GetProperty("added").GetInt32());
        Assert.Equal(0, attributes.GetProperty("skipped").GetInt32());
        Assert.Equal(3, attributes.GetProperty("rows").GetInt32());
        Assert.False(attributes.GetProperty("duplicate").GetBoolean());
        Assert.True(await reader.ReadAsync());
        Assert.True(JsonDocument.Parse(reader.GetString(6)).RootElement.GetProperty("duplicate").GetBoolean());
        await reader.CloseAsync();

        var everything = await ScalarAsync<string>("SELECT (SELECT * FROM audit.AuditEvents WHERE RunId = @R FOR JSON PATH);", ("@R", _runActive));
        foreach (var marker in new[] { contentMarker, referenceMarker, batchMarker, fieldMarker })
        {
            Assert.DoesNotContain(marker, everything, StringComparison.Ordinal);
            Assert.DoesNotContain(_host.Logs.Lines, line => line.Contains(marker, StringComparison.Ordinal));
        }
    }

    // ---------------------------------------------------------------- single add metadata

    /// <summary>The single add route writes the InputMetadata too: workflow source, run, version, step, batch, no row, typed fields; a text field is redacted by the shared filter; a wrong type is 422 naming the field only; too many fields is refused.</summary>
    [Fact]
    public async Task SingleAdd_WritesMetadata_RedactsText_AndRefusesWrongTypesByFieldName()
    {
        var created = await AddAsync(_runActive, _queueA, "add1#1", reference: "INV-1",
            fields: new object[] { new { name = "invoice", type = "text", value = "INV-1" }, new { name = "note", type = "text", value = "token Password=hunter2hunter2 end" }, new { name = "paid", type = "boolean", value = false } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var itemId = (await JsonOfAsync(created)).GetProperty("itemId").GetGuid();
        var raw = await ScalarAsync<string>("SELECT InputMetadata FROM queues.QueueItems WHERE ItemId = @I;", ("@I", itemId));
        Assert.DoesNotContain("hunter2hunter2", raw, StringComparison.Ordinal);
        var meta = JsonDocument.Parse(raw).RootElement;
        Assert.Equal("workflow", meta.GetProperty("source").GetString());
        Assert.Equal(_runActive, meta.GetProperty("runId").GetGuid());
        Assert.Equal(_versionA, meta.GetProperty("workflowVersionId").GetGuid());
        Assert.Equal("add1", meta.GetProperty("step").GetString());
        Assert.False(meta.TryGetProperty("row", out _));
        Assert.Equal("INV-1", meta.GetProperty("fields").GetProperty("invoice").GetString());
        Assert.False(meta.GetProperty("fields").GetProperty("paid").GetBoolean());

        const string marker = "WRONGTYPE-MARKER-5521";
        var wrong = await AddAsync(_runActive, _queueA, "add1#2", fields: new object[] { new { name = "amount", type = "number", value = marker } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        var text = await wrong.Content.ReadAsStringAsync();
        Assert.Equal("amount", JsonDocument.Parse(text).RootElement.GetProperty("field").GetString());
        Assert.DoesNotContain(marker, text, StringComparison.Ordinal);

        var thirtyOne = Enumerable.Range(0, 31).Select(i => (object)new { name = $"f{i}", type = "text", value = "x" }).ToArray();
        var tooMany = await AddAsync(_runActive, _queueA, "add1#3", fields: thirtyOne);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMany.StatusCode);
        Assert.False((await JsonOfAsync(tooMany)).TryGetProperty("field", out _));
        Assert.Equal(1, await ItemCountAsync(_queueA));
    }

    /// <summary>The Console add path writes InputMetadata with source console and no run, step or fields.</summary>
    [Fact]
    public async Task ConsoleAdd_WritesMetadataWithSourceConsole()
    {
        var response = await PostAsync($"/api/v1/queues/{_queueA}/items", new { specificContentJson = "{\"x\":1}", reference = "C-1", priority = 0 }, UserToken(Alice));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var itemId = (await JsonOfAsync(response)).GetProperty("itemId").GetGuid();
        var meta = JsonDocument.Parse(await ScalarAsync<string>("SELECT InputMetadata FROM queues.QueueItems WHERE ItemId = @I;", ("@I", itemId))).RootElement;
        Assert.Equal("console", meta.GetProperty("source").GetString());
        Assert.False(meta.TryGetProperty("runId", out _));
        Assert.False(meta.TryGetProperty("step", out _));
        Assert.False(meta.TryGetProperty("fields", out _));
    }

    // ---------------------------------------------------------------- lifecycle over the real consumer

    private static Task FinishRunAsync(Guid runId, string status, string? output, string? errorDetail = null) => ExecAsync(@"
        UPDATE execution.RunHistory SET Status = @S, StartedAt = COALESCE(StartedAt, SYSUTCDATETIME()), CompletedAt = COALESCE(CompletedAt, SYSUTCDATETIME()) WHERE RunId = @R AND Status NOT IN ('Completed', 'Failed', 'Cancelled');
        IF (@O IS NOT NULL OR @D IS NOT NULL) AND NOT EXISTS (SELECT 1 FROM execution.RunOutputs WHERE RunId = @R) INSERT INTO execution.RunOutputs (RunId, OutputPayloadJson, ErrorCategory, ErrorDetail) VALUES (@R, @O, CASE WHEN @D IS NULL THEN NULL ELSE 'ToolFailure' END, @D);",
        ("@R", runId), ("@S", status), ("@O", output), ("@D", errorDetail));

    private static string Finish(string lastNodeOutput, bool succeeded = true, string? cancelReason = null) =>
        JsonSerializer.Serialize(new { FinalNodeId = "end", Succeeded = succeeded, OutputSummary = "done", OutputPayloadJson = lastNodeOutput, Cancelled = cancelReason is not null, CancelReason = cancelReason });

    private async Task CycleAsync()
    {
        using var scope = _host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<QueueConsumerCycle>().RunCycleAsync(CancellationToken.None);
    }

    private async Task<List<Guid>> RunsOfItemAsync(Guid item)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT RunId FROM queues.QueueItemRuns WHERE ItemId = @I ORDER BY Attempt;", connection);
        command.Parameters.AddWithValue("@I", item);
        var runs = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            runs.Add(reader.GetGuid(0));
        }

        return runs;
    }

    private static async Task<(byte Status, int Retries, string? Error, JsonElement? Attempts, JsonElement? Output)> ItemAsync(Guid item)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT StatusId, RetryCount, ExceptionMessage, AttemptsData, OutputData FROM queues.QueueItems WHERE ItemId = @I;", connection);
        command.Parameters.AddWithValue("@I", item);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        JsonElement? Parse(int i) => reader.IsDBNull(i) ? null : JsonDocument.Parse(reader.GetString(i)).RootElement.Clone();
        return (reader.GetByte(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2), Parse(3), Parse(4));
    }

    /// <summary>
    /// The real consumer cycle over real rows. Item A: attempt 1 ends in a System error (retried), attempt 2 succeeds with a declared result and fields and an approval that waited; its AttemptsData has two
    /// entries, the summary counts both and says a person was needed, and OutputData holds the result and fields. Item B: an End step ended Failed with a declared reason: Business, NOT retried although
    /// retries remain. Item C: a rejected approval: Business APPROVAL_REJECTED, not retried. Item D: a person cancelled: outcome Cancelled, no category, not retried. Item E: an unreadable output still completes.
    /// </summary>
    [Fact]
    public async Task Lifecycle_AttemptsAcrossRetry_BusinessNotRetried_RejectedApproval_Cancel()
    {
        var performerGraph = "{\"startNodeId\":\"start\",\"nodes\":[{\"nodeId\":\"start\",\"nodeType\":\"terminal\",\"displayName\":\"Start\",\"properties\":{}}],\"edges\":[]}";
        var performerVersion = await NewVersionAsync(DevTenant, _projectA, performerGraph);
        var performerWorkflow = _workflows[^1];
        await ExecAsync("INSERT INTO registry.WorkflowPromotions (WorkflowId, Environment, PromotedVersionId) VALUES (@W, 'Dev', @V);", ("@W", performerWorkflow), ("@V", performerVersion));
        var performerQueue = await NewQueueAsync(DevTenant, _projectA, "performer", maxRetries: 3);
        var dispatcherVersion = await NewVersionAsync(DevTenant, _projectA, Graph(performerQueue));
        var dispatcherRun = await NewRunAsync(DevTenant, dispatcherVersion);
        await _host.Services.GetRequiredService<ITenantScopeRunner>().RunAsync(new MultiTenancyTenantId(DevTenant), async () =>
        {
            using var scope = _host.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ITriggerAdminService>().CreateQueueAsync(new WorkflowId(performerWorkflow), performerQueue, 5);
            return 0;
        });

        var created = await BulkAsync(dispatcherRun, performerQueue, "add1#1", Rows(5), batch: "life-1");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var ids = (await JsonOfAsync(created)).GetProperty("itemIds").EnumerateArray().Select(e => e.GetGuid()).ToList();
        var (a, b, c, d, e) = (ids[0], ids[1], ids[2], ids[3], ids[4]);

        await CycleAsync();   // claims all five and starts a run for each
        var firstRuns = new Dictionary<Guid, Guid>();
        foreach (var id in ids)
        {
            firstRuns[id] = Assert.Single(await RunsOfItemAsync(id));
        }

        var afterClaim = (await ItemAsync(a)).Attempts!.Value;
        var claimEntry = afterClaim.GetProperty("attempts")[0];
        Assert.Equal(1, claimEntry.GetProperty("n").GetInt32());
        Assert.Equal(firstRuns[a], claimEntry.GetProperty("runId").GetGuid());
        Assert.Equal(performerVersion, claimEntry.GetProperty("workflowVersionId").GetGuid());
        Assert.False(claimEntry.TryGetProperty("endedAt", out _));
        Assert.Equal(1, afterClaim.GetProperty("summary").GetProperty("attempts").GetInt32());

        await FinishRunAsync(firstRuns[a], "Failed", null, "ERP unavailable");
        await FinishRunAsync(firstRuns[b], "Completed", Finish("{\"queueDeclared\":true,\"queueItemFields\":{\"verdict\":\"rejected\"},\"queueFailure\":{\"reasonCode\":\"NO_PO\",\"errorMessage\":\"No purchase order\"}}", succeeded: false));
        await FinishRunAsync(firstRuns[c], "Cancelled", Finish("{}", succeeded: false, cancelReason: "ApprovalRejected"));
        await FinishRunAsync(firstRuns[d], "Cancelled", Finish("{}", succeeded: false, cancelReason: "CancellationRequested"));
        await FinishRunAsync(firstRuns[e], "Completed", "this is not json");
        await CycleAsync();   // outcomes: A is retried and claimed again with a new run; the rest are final

        var runsA = await RunsOfItemAsync(a);
        Assert.Equal(2, runsA.Count);
        var itemA = await ItemAsync(a);
        Assert.Equal(1, itemA.Retries);
        var entries = itemA.Attempts!.Value.GetProperty("attempts").EnumerateArray().ToList();
        Assert.Equal(2, entries.Count);
        Assert.Equal("Failed", entries[0].GetProperty("outcome").GetString());
        Assert.Equal("System", entries[0].GetProperty("category").GetString());
        Assert.Equal("TOOL_FAILURE", entries[0].GetProperty("reasonCode").GetString());
        Assert.Contains("ERP unavailable", entries[0].GetProperty("errorMessage").GetString(), StringComparison.Ordinal);
        Assert.Equal(runsA[1], entries[1].GetProperty("runId").GetGuid());
        Assert.False(entries[1].TryGetProperty("endedAt", out _));

        // Attempt 2 raised an approval that waited 90 seconds, and succeeds with a declared result and fields.
        await ExecAsync(@"INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, ResolvedBy, Decision, ResolvedAt, CreatedAt)
                          VALUES (NEWID(), @R, N'approve', 'Resolved', N'role:Approver', DATEADD(HOUR, 1, SYSUTCDATETIME()), @U, 'Approved', DATEADD(SECOND, -10, SYSUTCDATETIME()), DATEADD(SECOND, -100, SYSUTCDATETIME()));",
            ("@R", runsA[1]), ("@U", Alice));
        await FinishRunAsync(runsA[1], "Completed", Finish("{\"queueDeclared\":true,\"queueItemResult\":{\"entry\":\"E-1\"},\"queueItemFields\":{\"paid\":true,\"amount\":120.5}}"));
        await CycleAsync();

        itemA = await ItemAsync(a);
        Assert.Equal((byte)3, itemA.Status);
        var final = itemA.Attempts!.Value;
        entries = final.GetProperty("attempts").EnumerateArray().ToList();
        Assert.Equal("Successful", entries[1].GetProperty("outcome").GetString());
        Assert.Equal(1, entries[1].GetProperty("approvals").GetProperty("count").GetInt32());
        Assert.InRange(entries[1].GetProperty("approvals").GetProperty("waitSeconds").GetInt64(), 80, 100);
        Assert.Equal("end", entries[1].GetProperty("lastStep").GetString());
        var summary = final.GetProperty("summary");
        Assert.Equal(2, summary.GetProperty("attempts").GetInt32());
        Assert.True(summary.GetProperty("neededPerson").GetBoolean());
        Assert.True(summary.GetProperty("handlingSeconds").GetInt64() >= 0);
        Assert.True(summary.GetProperty("waitSeconds").GetInt64() >= 0);
        Assert.Equal("E-1", itemA.Output!.Value.GetProperty("result").GetProperty("entry").GetString());
        Assert.True(itemA.Output!.Value.GetProperty("fields").GetProperty("paid").GetBoolean());
        Assert.Equal("Successful", itemA.Output!.Value.GetProperty("outcome").GetString());
        Assert.Equal(1, itemA.Output!.Value.GetProperty("v").GetInt32());

        var itemB = await ItemAsync(b);
        Assert.Equal((byte)4, itemB.Status);
        Assert.Equal(1, itemB.Retries);
        Assert.Single(await RunsOfItemAsync(b));
        var bEntry = itemB.Attempts!.Value.GetProperty("attempts")[0];
        Assert.Equal("Business", bEntry.GetProperty("category").GetString());
        Assert.Equal("NO_PO", bEntry.GetProperty("reasonCode").GetString());
        Assert.Equal("No purchase order", bEntry.GetProperty("errorMessage").GetString());
        Assert.Equal("rejected", itemB.Output!.Value.GetProperty("fields").GetProperty("verdict").GetString());
        Assert.Equal("Failed", itemB.Output!.Value.GetProperty("outcome").GetString());

        var itemC = await ItemAsync(c);
        Assert.Equal((byte)4, itemC.Status);
        Assert.Single(await RunsOfItemAsync(c));
        Assert.Equal("APPROVAL_REJECTED", itemC.Attempts!.Value.GetProperty("attempts")[0].GetProperty("reasonCode").GetString());
        Assert.Equal("Business", itemC.Attempts!.Value.GetProperty("attempts")[0].GetProperty("category").GetString());

        var itemD = await ItemAsync(d);
        Assert.Equal((byte)4, itemD.Status);
        Assert.Single(await RunsOfItemAsync(d));
        var dEntry = itemD.Attempts!.Value.GetProperty("attempts")[0];
        Assert.Equal("Cancelled", dEntry.GetProperty("outcome").GetString());
        Assert.False(dEntry.TryGetProperty("category", out _));
        Assert.Equal("Cancelled", itemD.Output!.Value.GetProperty("outcome").GetString());

        var itemE = await ItemAsync(e);
        Assert.Equal((byte)3, itemE.Status);
        Assert.Equal("Successful", itemE.Output!.Value.GetProperty("outcome").GetString());

        // The list API shows the new pieces and filters by category, through the real route.
        var list = await JsonOfAsync(await GetAsync($"/api/v1/queues/{performerQueue}/items?category=business", UserToken(Alice)));
        var businessItems = list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("itemId").GetGuid()).ToHashSet();
        Assert.Equal(new HashSet<Guid> { b, c }, businessItems);
        var shown = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("itemId").GetGuid() == b);
        Assert.Equal("workflow", shown.GetProperty("addedBy").GetProperty("source").GetString());
        Assert.Equal(dispatcherRun, shown.GetProperty("addedBy").GetProperty("runId").GetGuid());
        Assert.Equal("NO_PO", shown.GetProperty("reasonCode").GetString());
        Assert.Equal("Business", shown.GetProperty("category").GetString());
        Assert.Equal(1, shown.GetProperty("attemptsSummary").GetProperty("attempts").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await GetAsync($"/api/v1/queues/{performerQueue}/items?category=other", UserToken(Alice))).StatusCode);

        var detail = await JsonOfAsync(await GetAsync($"/api/v1/queues/{performerQueue}/items/{a}", UserToken(Alice)));
        Assert.Equal(2, detail.GetProperty("attempts").GetProperty("attempts").GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync($"/api/v1/queues/{performerQueue}/items/{Guid.NewGuid()}", UserToken(Alice))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync($"/api/v1/queues/{performerQueue}/items/{a}", UserToken(Victor))).StatusCode);
    }

    /// <summary>
    /// Owner fix B (2026-11-28) over the real consumer cycle: a run recorded Completed with Succeeded=false and NO declared failure (a broken step the run did not stop on) is saved System and retried up to
    /// MaxRetries, never Business BUSINESS_FAILED; the same recorded shape WITH the End step's declared failure is Business and not retried.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. A performer queue (MaxRetries 3) with two items.
    /// 2. Claim both; finish item 1's run Completed, Succeeded=false, output carries no declaration; item 2's run Completed, Succeeded=false with queueDeclared and queueFailure.
    /// 3. Run the cycle: item 1 has a second run (retried), its first attempt entry is System with reason code RUN_FAILED; item 2 is final Business and has one run.
    /// </remarks>
    [Fact]
    public async Task CompletedNotSucceeded_WithoutDeclaredFailure_IsSystemAndRetried_DeclaredIsBusiness()
    {
        var performerGraph = "{\"startNodeId\":\"start\",\"nodes\":[{\"nodeId\":\"start\",\"nodeType\":\"terminal\",\"displayName\":\"Start\",\"properties\":{}}],\"edges\":[]}";
        var performerVersion = await NewVersionAsync(DevTenant, _projectA, performerGraph);
        var performerWorkflow = _workflows[^1];
        await ExecAsync("INSERT INTO registry.WorkflowPromotions (WorkflowId, Environment, PromotedVersionId) VALUES (@W, 'Dev', @V);", ("@W", performerWorkflow), ("@V", performerVersion));
        var performerQueue = await NewQueueAsync(DevTenant, _projectA, "performer-fixb", maxRetries: 3);
        var dispatcherVersion = await NewVersionAsync(DevTenant, _projectA, Graph(performerQueue));
        var dispatcherRun = await NewRunAsync(DevTenant, dispatcherVersion);
        await _host.Services.GetRequiredService<ITenantScopeRunner>().RunAsync(new MultiTenancyTenantId(DevTenant), async () =>
        {
            using var scope = _host.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ITriggerAdminService>().CreateQueueAsync(new WorkflowId(performerWorkflow), performerQueue, 5);
            return 0;
        });

        var created = await BulkAsync(dispatcherRun, performerQueue, "add1#1", Rows(2), batch: "fixb-1");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var ids = (await JsonOfAsync(created)).GetProperty("itemIds").EnumerateArray().Select(e => e.GetGuid()).ToList();
        var (broken, declared) = (ids[0], ids[1]);

        await CycleAsync();
        var brokenRun = Assert.Single(await RunsOfItemAsync(broken));
        var declaredRun = Assert.Single(await RunsOfItemAsync(declared));
        await FinishRunAsync(brokenRun, "Completed", Finish("{\"decision\":\"carried\"}", succeeded: false));
        await FinishRunAsync(declaredRun, "Completed", Finish("{\"queueDeclared\":true,\"queueFailure\":{\"reasonCode\":\"BUSINESS_FAILED\"}}", succeeded: false));
        await CycleAsync();

        Assert.Equal(2, (await RunsOfItemAsync(broken)).Count);
        var brokenItem = await ItemAsync(broken);
        Assert.Equal(1, brokenItem.Retries);
        Assert.NotEqual((byte)4, brokenItem.Status);
        var entry = brokenItem.Attempts!.Value.GetProperty("attempts")[0];
        Assert.Equal("System", entry.GetProperty("category").GetString());
        Assert.Equal("RUN_FAILED", entry.GetProperty("reasonCode").GetString());

        var declaredItem = await ItemAsync(declared);
        Assert.Equal((byte)4, declaredItem.Status);
        Assert.Single(await RunsOfItemAsync(declared));
        Assert.Equal("Business", declaredItem.Attempts!.Value.GetProperty("attempts")[0].GetProperty("category").GetString());
    }

    // ---------------------------------------------------------------- item detail content

    /// <summary>The item detail carries the content as JSON; the list and the CSV never do; a user outside the project gets the same 404 as for a missing item; the content is not written to the audit trail.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Add one item with a marker in its content through the bulk route.
    /// 2. Alice (Admin) reads the detail: content is the stored object, attempts and item are still there.
    /// 3. The list rows and the CSV text do not hold the content (the CSV keeps only reporting fields).
    /// 4. Victor (member of nothing) and a missing item id get the same 404 body.
    /// 5. A blank stored content gives content null.
    /// </remarks>
    [Fact]
    public async Task ItemDetail_ReturnsContent_ListAndCsvDoNot_And404IsIdentical()
    {
        const string marker = "DETAIL-CONTENT-MARKER-7743";
        Assert.Equal(HttpStatusCode.Created, (await BulkAsync(_runActive, _queueA, "add1#1", Rows(1, content: i => new { note = marker, nested = new { n = 5 } }), batch: "detail-batch")).StatusCode);
        var itemId = await ScalarAsync<Guid>("SELECT TOP (1) ItemId FROM queues.QueueItems WHERE QueueId = @Q;", ("@Q", _queueA));

        var detail = await JsonOfAsync(await GetAsync($"/api/v1/queues/{_queueA}/items/{itemId}", UserToken(Alice)));
        Assert.Equal(marker, detail.GetProperty("content").GetProperty("note").GetString());
        Assert.Equal(5, detail.GetProperty("content").GetProperty("nested").GetProperty("n").GetInt32());
        Assert.Equal(itemId, detail.GetProperty("item").GetProperty("itemId").GetGuid());
        Assert.True(detail.TryGetProperty("attempts", out _));

        var listText = await (await GetAsync($"/api/v1/queues/{_queueA}/items", UserToken(Alice))).Content.ReadAsStringAsync();
        Assert.DoesNotContain(marker, listText, StringComparison.Ordinal);
        Assert.DoesNotContain("\"content\"", listText, StringComparison.OrdinalIgnoreCase);
        var csvText = await (await GetAsync($"/api/v1/queues/{_queueA}/items/export", UserToken(Alice))).Content.ReadAsStringAsync();
        Assert.DoesNotContain(marker, csvText, StringComparison.Ordinal);

        var foreign = await GetAsync($"/api/v1/queues/{_queueA}/items/{itemId}", UserToken(Victor));
        var missing = await GetAsync($"/api/v1/queues/{_queueA}/items/{Guid.NewGuid()}", UserToken(Alice));
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.DoesNotContain(marker, await foreign.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM audit.AuditEvents WHERE OccurredAtUtc >= @S AND Attributes LIKE @M;", ("@S", _started), ("@M", "%" + marker + "%")));

        await ExecAsync("UPDATE queues.QueueItems SET SpecificContent = N'' WHERE ItemId = @I;", ("@I", itemId));
        var blank = await JsonOfAsync(await GetAsync($"/api/v1/queues/{_queueA}/items/{itemId}", UserToken(Alice)));
        Assert.Equal(JsonValueKind.Null, blank.GetProperty("content").ValueKind);
    }

    // ---------------------------------------------------------------- csv route

    /// <summary>The export route: Alice (Admin) gets text/csv with a fixed attachment name and the row cap headers; the rows and the field columns are there, with formula characters neutralised; Victor (member of nothing) and an unknown queue get the same 404; a bad category is 400; the export is audited with counts and filters only.</summary>
    [Fact]
    public async Task CsvExport_Route_ProjectGate_Headers_AndAudit()
    {
        const string marker = "CSV-CONTENT-MARKER-1188";
        var created = await BulkAsync(_runActive, _queueA, "add1#1", Rows(3, content: i => new { secret = marker }, reference: i => i == 1 ? "=SUM(1)" : $"R-{i}"), batch: "csv-batch",
            reportingFields: new object[] { new { name = "amount", type = "number", value = 7 } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var ok = await GetAsync($"/api/v1/queues/{_queueA}/items/export?batchId=csv-batch", UserToken(Alice));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.StartsWith("text/csv", ok.Content.Headers.ContentType!.ToString(), StringComparison.Ordinal);
        Assert.Equal("attachment", ok.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("work-queue-items.csv", ok.Content.Headers.ContentDisposition.FileName!.Trim('"'));
        Assert.Equal("10000", ok.Headers.GetValues("X-Export-Row-Cap").Single());
        Assert.Equal("false", ok.Headers.GetValues("X-Export-Truncated").Single());
        Assert.Contains("no-store", ok.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        var csv = await ok.Content.ReadAsStringAsync();
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        Assert.Contains("\"in_amount\"", lines[0], StringComparison.Ordinal);
        Assert.Contains("\"'=SUM(1)\"", csv, StringComparison.Ordinal);
        Assert.DoesNotContain(marker, csv, StringComparison.Ordinal);
        Assert.Equal(10_000, AgentPlatform.WebApiGateway.Api.Controllers.QueuesController.ExportRowCap);

        var denied = await GetAsync($"/api/v1/queues/{_queueA}/items/export", UserToken(Victor));
        var unknown = await GetAsync($"/api/v1/queues/{Guid.NewGuid()}/items/export", UserToken(Victor));
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await GetAsync($"/api/v1/queues/{_queueA}/items/export?category=nope", UserToken(Alice))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await GetAsync($"/api/v1/queues/{_queueA}/items/export?status=7", UserToken(Alice))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync($"/api/v1/queues/{_queueA}/items/export", Token(DevTenant))).StatusCode);

        var audit = await ScalarAsync<string>("SELECT TOP (1) Attributes FROM audit.AuditEvents WHERE EventType = 'queues.items.exported' AND Outcome = 'Granted' AND UserId = @U AND OccurredAtUtc >= @S ORDER BY Sequence DESC;", ("@U", Alice), ("@S", _started));
        var attributes = JsonDocument.Parse(audit).RootElement;
        Assert.Equal(_queueA, attributes.GetProperty("queueId").GetGuid());
        Assert.Equal(3, attributes.GetProperty("returned").GetInt32());
        Assert.False(attributes.GetProperty("truncated").GetBoolean());
        Assert.True(attributes.GetProperty("hasBatchFilter").GetBoolean());
        Assert.DoesNotContain("csv-batch", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(marker, audit, StringComparison.Ordinal);
        Assert.DoesNotContain("=SUM", audit, StringComparison.Ordinal);
    }
}
