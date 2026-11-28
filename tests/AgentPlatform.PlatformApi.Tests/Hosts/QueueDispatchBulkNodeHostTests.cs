// File: QueueDispatchBulkNodeHostTests.cs
// The Add to work queue step in BULK mode, end to end (build-queue-dispatch, owner decisions of 2026-11-28): the Runner's real binding resolution (NodeBindings, with the For Each item binding and
// row numbers), the real AddToQueueNodeExecutor, the real HttpQueueDispatchClient (a tenant-scoped service token minted per call) over the real Platform API host, the real bulk route, scope
// reader, store and audit writer on the shared test database.
// Covered: one node-level call adds one item per row with the typed reporting fields stored in InputMetadata and the row number; a replay of the SAME step visit adds no new rows and answers
// duplicate true with the same item ids; the next visit with the same references skips (OnDuplicate skip) or adds nothing and fails (OnDuplicate fail); a Runner-side row error and a wrong
// field type send nothing and name the row and field; a queue the run's graph does not name is the one QUEUE_NOT_FOUND.
// Fixed tenants and users only (CLAUDE.md, owner 2026-11-28): the seeded Dev Tenant and Alice; nothing creates a tenant or a user. Inside Dev Tenant the class creates its own uniquely named project,
// queues, workflow version and run and removes them at the end (audit rows are append-only and stay).

using System.Net.Http.Headers;
using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.QueuesService.Domain.Dispatch;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>Bulk add through the Runner's real client over the real host.</summary>
[Collection(PlatformHostCollection.Name)]
public sealed class QueueDispatchBulkNodeHostTests : IClassFixture<QueueDispatchBulkNodeHostTests.HostFixture>, IAsyncLifetime
{
    /// <summary>A host with the default caps.</summary>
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
    private static readonly Guid Alice = new("22222222-2222-2222-2222-222222222301");

    private readonly PlatformHostFactory _host;
    private readonly string _prefix = $"QBN-{Guid.NewGuid():N}"[..16];
    private Guid _project;
    private Guid _queue;
    private Guid _otherQueue;
    private Guid _workflow;
    private Guid _version;
    private Guid _run;

    /// <summary>Creates the test class.</summary>
    /// <param name="fixture">The shared host.</param>
    public QueueDispatchBulkNodeHostTests(HostFixture fixture) => _host = fixture.Host;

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

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        _project = Guid.NewGuid();
        _queue = Guid.NewGuid();
        _otherQueue = Guid.NewGuid();
        _workflow = Guid.NewGuid();
        _version = Guid.NewGuid();
        _run = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());", ("@P", _project), ("@T", DevTenant), ("@N", $"{_prefix} A"), ("@U", Alice));
        await ExecAsync("INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, @P, @N);", ("@Q", _queue), ("@T", DevTenant), ("@P", _project), ("@N", $"{_prefix} q"));
        await ExecAsync("INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, @P, @N);", ("@Q", _otherQueue), ("@T", DevTenant), ("@P", _project), ("@N", $"{_prefix} other"));
        var graph = "{\"startNodeId\":\"add1\",\"nodes\":[{\"nodeId\":\"add1\",\"nodeType\":\"queue.add_item\",\"displayName\":\"Add\",\"properties\":{\"QueueId\":\"" + _queue + "\",\"Content\":\"{}\"}},"
            + "{\"nodeId\":\"end\",\"nodeType\":\"terminal\",\"displayName\":\"End\",\"properties\":{}}],\"edges\":[]}";
        await ExecAsync(@"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, 'bulk node test', @U, SYSUTCDATETIME(), @P);
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 1, @G, HASHBYTES('SHA2_256', @G), 'Draft', @U, SYSUTCDATETIME());",
            ("@W", _workflow), ("@T", DevTenant), ("@N", $"{_prefix} wf"), ("@U", Alice), ("@P", _project), ("@V", _version), ("@G", graph));
        await ExecAsync("INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, Status, DtfInstanceId, StartedAt) VALUES (@R, @T, @V, 'Running', @D, SYSUTCDATETIME());",
            ("@R", _run), ("@T", DevTenant), ("@V", _version), ("@D", $"{_prefix}-{_run:N}"));
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        async Task Try(string sql)
        {
            try
            {
                await ExecAsync(sql, ("@P", _prefix + "%"), ("@R", _run), ("@W", _workflow));
            }
            catch (SqlException)
            {
            }
        }

        await Try("DELETE FROM queues.QueueItemRuns WHERE ItemId IN (SELECT i.ItemId FROM queues.QueueItems i JOIN queues.WorkQueues q ON q.QueueId = i.QueueId WHERE q.Name LIKE @P);");
        await Try("DELETE FROM queues.QueueItems WHERE QueueId IN (SELECT QueueId FROM queues.WorkQueues WHERE Name LIKE @P);");
        await Try("DELETE FROM queues.WorkQueues WHERE Name LIKE @P;");
        await Try("DELETE FROM execution.RunHistory WHERE RunId = @R;");
        await Try("DELETE FROM registry.WorkflowVersions WHERE WorkflowId = @W;");
        await Try("DELETE FROM registry.WorkflowDefinitions WHERE WorkflowId = @W;");
        await Try("DELETE FROM projects.Projects WHERE Name LIKE @P;");
    }

    /// <summary>Mints the same tenant-scoped service token the Runner's handler would, from the ambient ServiceCallScope.</summary>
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

    private AddToQueueNodeExecutor Executor() =>
        new(new HttpQueueDispatchClient(_host.CreateDefaultClient(new ScopedTokenHandler()), NullLogger<HttpQueueDispatchClient>.Instance));

    private static string RowsJson(params (string Invoice, object Amount)[] rows) =>
        "[" + string.Join(",", rows.Select(r => JsonSerializer.Serialize(new Dictionary<string, object> { ["Invoice"] = r.Invoice, ["Amount"] = r.Amount }))) + "]";

    /// <summary>Resolves the step the way the orchestrator does (the pure NodeBindings call over a scope holding the read step's rows), then builds its node context.</summary>
    private NodeContext Step(Guid queue, int visit, string rowsJson, string onDuplicate = "skip", string? fields = null, string? nodeId = null)
    {
        var properties = new Dictionary<string, string>
        {
            ["QueueId"] = queue.ToString(),
            ["Mode"] = "bulk",
            ["Rows"] = "{{nodes.read.output.rows}}",
            ["Content"] = "{\"invoice\":\"{{item.Invoice}}\",\"amount\":\"{{item.Amount}}\",\"sourceRow\":\"{{item._row}}\"}",
            ["Reference"] = "{{item.Invoice}}",
            ["BatchId"] = "bulk-batch",
            ["OnDuplicate"] = onDuplicate,
        };
        if (fields is not null)
        {
            properties["ReportingFields"] = fields;
        }

        var scope = new BindingScope(null, new Dictionary<string, RetainedOutput> { ["read"] = new RetainedOutput("{\"rows\":" + rowsJson + "}", false, 10) }, new Dictionary<string, AssetBindingValue>(), null);
        Assert.True(NodeBindings.TryResolveForNode("queue.add_item", properties, scope, out var resolved, out _, out var error), error);
        return new NodeContext(_run, DevTenant, nodeId ?? "add1", "queue.add_item", resolved, NodeVisitCount: visit, PreviousOutputPayloadJson: null, ExternalEventPayloadJson: null);
    }

    private Task<int> ItemCountAsync() => ScalarAsync<int>("SELECT COUNT(*) FROM queues.QueueItems WHERE QueueId = @Q;", ("@Q", _queue));

    private const string AmountField = "[{\"name\":\"amount\",\"value\":\"{{item.Amount}}\",\"type\":\"number\"},{\"name\":\"region\",\"value\":\"EMEA\",\"type\":\"text\"}]";

    /// <summary>One node-level call adds one item per row (content, reference, batch, reporting fields in InputMetadata, the row number), and a replay of the same step visit adds nothing.</summary>
    [Fact]
    public async Task Bulk_OneCallAddsEveryRow_AndAReplayAddsNothing()
    {
        var rows = RowsJson(("INV-1", 10), ("INV-2", 20.5), ("INV-3", 30));
        var first = await Executor().ExecuteAsync(Step(_queue, 1, rows, fields: AmountField), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, first.Status);
        using var output = JsonDocument.Parse(first.OutputPayloadJson!);
        Assert.Equal(3, output.RootElement.GetProperty("added").GetInt32());
        Assert.Equal(0, output.RootElement.GetProperty("skipped").GetInt32());
        Assert.False(output.RootElement.GetProperty("duplicate").GetBoolean());
        var ids = output.RootElement.GetProperty("itemIds").EnumerateArray().Select(i => i.GetGuid()).ToList();
        Assert.Equal(3, ids.Count);
        Assert.Equal(3, await ItemCountAsync());

        // The second row's stored content and InputMetadata: typed fields, the row position and the batch.
        var content = await ScalarAsync<string>("SELECT SpecificContent FROM queues.QueueItems WHERE ItemId = @I;", ("@I", ids[1]));
        using var contentDoc = JsonDocument.Parse(content);
        Assert.Equal("INV-2", contentDoc.RootElement.GetProperty("invoice").GetString());
        Assert.Equal(20.5, contentDoc.RootElement.GetProperty("amount").GetDouble());
        Assert.Equal(2, contentDoc.RootElement.GetProperty("sourceRow").GetInt32());
        var metadata = await ScalarAsync<string>("SELECT InputMetadata FROM queues.QueueItems WHERE ItemId = @I;", ("@I", ids[1]));
        using var meta = JsonDocument.Parse(metadata);
        Assert.Equal("workflow", meta.RootElement.GetProperty("source").GetString());
        Assert.Equal(2, meta.RootElement.GetProperty("row").GetInt32());
        Assert.Equal("add1", meta.RootElement.GetProperty("step").GetString());
        Assert.Equal(20.5, meta.RootElement.GetProperty("fields").GetProperty("amount").GetDouble());
        Assert.Equal("EMEA", meta.RootElement.GetProperty("fields").GetProperty("region").GetString());
        Assert.Equal("INV-2", await ScalarAsync<string>("SELECT Reference FROM queues.QueueItems WHERE ItemId = @I;", ("@I", ids[1])));

        // The same activity replayed (same step visit, same rows) adds no new rows and answers with the same ids.
        var replay = await Executor().ExecuteAsync(Step(_queue, 1, rows, fields: AmountField), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, replay.Status);
        using var replayOutput = JsonDocument.Parse(replay.OutputPayloadJson!);
        Assert.True(replayOutput.RootElement.GetProperty("duplicate").GetBoolean());
        Assert.Equal(ids, replayOutput.RootElement.GetProperty("itemIds").EnumerateArray().Select(i => i.GetGuid()).ToList());
        Assert.Equal(3, await ItemCountAsync());
    }

    /// <summary>A later visit with references already used: skip leaves those rows out and counts them; fail adds nothing and fails with the stable code and a work queue text.</summary>
    [Fact]
    public async Task Bulk_DuplicateReferences_SkipOrFail()
    {
        Assert.Equal(NodeExecutionStatus.Succeeded, (await Executor().ExecuteAsync(Step(_queue, 1, RowsJson(("INV-1", 1), ("INV-2", 2))), CancellationToken.None)).Status);
        Assert.Equal(2, await ItemCountAsync());

        var skip = await Executor().ExecuteAsync(Step(_queue, 2, RowsJson(("INV-2", 2), ("INV-9", 9))), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, skip.Status);
        using var skipOutput = JsonDocument.Parse(skip.OutputPayloadJson!);
        Assert.Equal(1, skipOutput.RootElement.GetProperty("added").GetInt32());
        Assert.Equal(1, skipOutput.RootElement.GetProperty("skipped").GetInt32());
        Assert.Equal(3, await ItemCountAsync());

        var fail = await Executor().ExecuteAsync(Step(_queue, 3, RowsJson(("INV-1", 1), ("INV-10", 10)), onDuplicate: "fail"), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Failed, fail.Status);
        Assert.Equal(NodeErrorCategory.Validation, fail.ErrorCategory);
        Assert.StartsWith(QueueDispatchCodes.ReferenceExists + ": ", fail.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("work queue", fail.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(3, await ItemCountAsync());
    }

    /// <summary>A row without a value and a wrong field type send nothing: the row and field are named, the value never is, and the queue stays empty.</summary>
    [Fact]
    public async Task Bulk_RowAndFieldErrors_AddNothing_AndNameNoValue()
    {
        const string secret = "SECRET-AMOUNT-777";
        var missing = await Executor().ExecuteAsync(Step(_queue, 1, "[{\"Invoice\":\"A\",\"Amount\":1},{\"Amount\":2}]"), CancellationToken.None);
        Assert.Equal("QUEUE_ROW_INVALID: Bulk: row 2 has no value for \"invoice\". Nothing was added.", missing.ErrorMessage);

        var wrongType = await Executor().ExecuteAsync(Step(_queue, 2, "[{\"Invoice\":\"A\",\"Amount\":1},{\"Invoice\":\"B\",\"Amount\":\"" + secret + "\"}]", fields: AmountField), CancellationToken.None);
        Assert.Equal("QUEUE_FIELD_INVALID: Bulk: row 2: the reporting field \"amount\" has the wrong type or is too long. Nothing was added.", wrongType.ErrorMessage);
        Assert.DoesNotContain(secret, wrongType.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, await ItemCountAsync());
    }

    /// <summary>A queue the run's pinned graph does not name for this step is the one QUEUE_NOT_FOUND, and nothing is added to it.</summary>
    [Fact]
    public async Task Bulk_AQueueTheGraphDoesNotName_IsQueueNotFound()
    {
        var result = await Executor().ExecuteAsync(Step(_otherQueue, 1, RowsJson(("INV-1", 1))), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.StartsWith(QueueDispatchCodes.QueueNotFound + ": ", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM queues.QueueItems WHERE QueueId = @Q;", ("@Q", _otherQueue)));
        var ghost = await Executor().ExecuteAsync(Step(_queue, 1, RowsJson(("INV-1", 1)), nodeId: "ghost"), CancellationToken.None);
        Assert.StartsWith(QueueDispatchCodes.QueueNotFound + ": ", ghost.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, await ItemCountAsync());
    }

    /// <summary>The server-side read of what a bulk step added: the real Read step returns the new item shape with the input fields and the source.</summary>
    [Fact]
    public async Task Bulk_ThenTheReadStep_SeesTheItemsWithTheirInputFields()
    {
        var rows = RowsJson(("INV-1", 10), ("INV-2", 20));
        Assert.Equal(NodeExecutionStatus.Succeeded, (await Executor().ExecuteAsync(Step(_queue, 1, rows, fields: AmountField), CancellationToken.None)).Status);

        var read = new ReadQueueItemsNodeExecutor(new HttpQueueDispatchClient(_host.CreateDefaultClient(new ScopedTokenHandler()), NullLogger<HttpQueueDispatchClient>.Instance));
        var readGraph = "{\"startNodeId\":\"read1\",\"nodes\":[{\"nodeId\":\"read1\",\"nodeType\":\"queue.read_items\",\"displayName\":\"Read\",\"properties\":{\"QueueId\":\"" + _queue + "\"}},"
            + "{\"nodeId\":\"add1\",\"nodeType\":\"queue.add_item\",\"displayName\":\"Add\",\"properties\":{\"QueueId\":\"" + _queue + "\",\"Content\":\"{}\"}}],\"edges\":[]}";
        await ExecAsync("UPDATE registry.WorkflowVersions SET GraphDocument = @G WHERE WorkflowVersionId = @V;", ("@G", readGraph), ("@V", _version));
        var result = await read.ExecuteAsync(
            new NodeContext(_run, DevTenant, "read1", "queue.read_items", new Dictionary<string, string> { ["QueueId"] = _queue.ToString() }, NodeVisitCount: 1, PreviousOutputPayloadJson: null, ExternalEventPayloadJson: null),
            CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        using var output = JsonDocument.Parse(result.OutputPayloadJson!);
        var items = output.RootElement.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());
        Assert.Equal("workflow", items[0].GetProperty("source").GetString());
        Assert.Equal(_run, items[0].GetProperty("addedByRunId").GetGuid());
        // Rows of one bulk call share a creation time, so the order between them is not promised: compare as a set.
        Assert.Equal(new[] { 10d, 20d }, items.EnumerateArray().Select(i => i.GetProperty("inputFields").GetProperty("amount").GetDouble()).OrderBy(a => a).ToArray());
        Assert.True(output.RootElement.GetProperty("untrusted").GetBoolean());
    }
}
