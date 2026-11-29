// File: QueueBulkAndEndStepTests.cs
// Unit tests of the work queue steps' bulk mode, reporting fields and the End step's queue item data (build-queue-dispatch, owner decisions of 2026-11-28): per-row evaluation with the For Each
// item binding and row numbers, the one bulk call and its idempotency key, row and field errors that name the row and FIELD and never a value, MaxRows, duplicate-reference and replay
// mapping, redaction of reporting text, and the terminal node's queueItemResult / queueItemFields / queueFailure output for a Succeeded and a Failed end. A recording fake stands in for the
// Platform API; the real client and routes are exercised in AgentPlatform.PlatformApi.Tests (QueueDispatchBulkNodeHostTests).

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Dispatch;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Unit;

/// <summary>Bulk add, reporting fields and End step data.</summary>
public sealed class QueueBulkAndEndStepTests
{
    private static readonly Guid Run = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000011");
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111112");
    private static readonly Guid Queue = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000012");
    private const string SecretValue = "TOPSECRET-VALUE-123";

    private sealed class FakeClient : IQueueDispatchClient
    {
        public List<QueueDispatchBulkRequest> Bulks { get; } = new();

        public List<QueueDispatchAddRequest> Adds { get; } = new();

        public Func<QueueDispatchBulkRequest, QueueDispatchBulkResponse> OnBulk { get; set; } =
            r => new QueueDispatchBulkResponse(null, false, null, null, null, r.Items.Count, 0, r.Items.Select(_ => Guid.NewGuid()).ToList(), false);

        public Task<QueueDispatchAddResponse> AddAsync(Guid tenantId, Guid runId, QueueDispatchAddRequest request, CancellationToken cancellationToken)
        {
            Adds.Add(request);
            return Task.FromResult(new QueueDispatchAddResponse(null, false, Guid.NewGuid(), false));
        }

        public Task<QueueDispatchBulkResponse> AddBulkAsync(Guid tenantId, Guid runId, QueueDispatchBulkRequest request, CancellationToken cancellationToken)
        {
            Bulks.Add(request);
            return Task.FromResult(OnBulk(request));
        }

        public Task<QueueDispatchReadResponse> ReadAsync(Guid tenantId, Guid runId, QueueDispatchReadRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new QueueDispatchReadResponse(null, false, false, "[]"));
    }

    /// <summary>Masks the test secret the way the shared filter masks a real one.</summary>
    private sealed class MaskingFilter : IRedactionFilter
    {
        public string Redact(string content) => content.Replace(SecretValue, "[REDACTED]", StringComparison.Ordinal);
    }

    private static NodeContext Context(string type, string nodeId, int visit, IReadOnlyDictionary<string, string> properties, string? previous = null) =>
        new(Run, Tenant, nodeId, type, properties, NodeVisitCount: visit, PreviousOutputPayloadJson: previous, ExternalEventPayloadJson: null);

    private static BindingScope ScopeWithRows(string rowsJson) =>
        new(null, new Dictionary<string, RetainedOutput> { ["read"] = new RetainedOutput("{\"rows\":" + rowsJson + "}", false, 10) }, new Dictionary<string, AssetBindingValue>(), null);

    private static Dictionary<string, string> BulkProperties(params (string Key, string Value)[] extra)
    {
        var properties = new Dictionary<string, string>
        {
            ["QueueId"] = Queue.ToString(),
            ["Mode"] = "bulk",
            ["Rows"] = "{{nodes.read.output.rows}}",
            ["Content"] = "{\"invoice\":\"{{item.Invoice}}\",\"amount\":\"{{item.Amount}}\",\"row\":\"{{item._row}}\"}",
            ["Reference"] = "{{item.Invoice}}",
        };
        foreach (var (key, value) in extra)
        {
            properties[key] = value;
        }

        return properties;
    }

    /// <summary>Runs the orchestrator-side resolution (the pure function the orchestrator calls) and then the executor, like a real step.</summary>
    private static async Task<(NodeResult Result, FakeClient Client)> RunBulkAsync(Dictionary<string, string> properties, string rowsJson, FakeClient? client = null, int visit = 1, IRedactionFilter? filter = null)
    {
        client ??= new FakeClient();
        Assert.True(NodeBindings.TryResolveForNode("queue.add_item", properties, ScopeWithRows(rowsJson), out var resolved, out _, out var error), error);
        var result = await new AddToQueueNodeExecutor(client, filter).ExecuteAsync(Context("queue.add_item", "add1", visit, resolved), CancellationToken.None);
        return (result, client);
    }

    // ---------------------------------------------------------------- bulk resolution

    /// <summary>Each row is bound as {{item.X}} through the For Each frame; {{item._row}} is the row's own number when it has one, else its 1-based position; the reference is per row.</summary>
    [Fact]
    public void Bulk_EvaluatesEveryRow_WithTheItemBinding_AndRowNumbers()
    {
        var properties = BulkProperties();
        Assert.True(NodeBindings.TryResolveForNode("queue.add_item", properties, ScopeWithRows("[{\"Invoice\":\"A-1\",\"Amount\":12.5},{\"Invoice\":\"B-2\",\"Amount\":3,\"_row\":9}]"), out var resolved, out _, out var error), error);
        using var document = JsonDocument.Parse(resolved["BulkItemsResolved"]);
        var items = document.RootElement.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());
        Assert.Equal(1, items[0].GetProperty("row").GetInt32());
        Assert.Equal(2, items[1].GetProperty("row").GetInt32());
        Assert.Equal("A-1", items[0].GetProperty("content").GetProperty("invoice").GetString());
        Assert.Equal(12.5, items[0].GetProperty("content").GetProperty("amount").GetDouble());
        Assert.Equal(1, items[0].GetProperty("content").GetProperty("row").GetInt32());
        Assert.Equal(9, items[1].GetProperty("content").GetProperty("row").GetInt32());
        Assert.Equal("B-2", items[1].GetProperty("reference").GetString());
        // The authored text stays beside the resolved copy and QueueId stays literal.
        Assert.Contains("{{item.Invoice}}", resolved["Content"], StringComparison.Ordinal);
    }

    /// <summary>A bad list is a stable refusal recorded as data (the binding step itself succeeds), and nothing leaks a value.</summary>
    [Theory]
    [InlineData("[]")]
    [InlineData("\"not a list\"")]
    [InlineData("{\"a\":1}")]
    [InlineData("null")]
    public async Task Bulk_MissingNonListOrEmptyRows_FailWithAStableCode(string rowsJson)
    {
        var (result, client) = await RunBulkAsync(BulkProperties(), rowsJson);
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Equal("QUEUE_BULK_ROWS_MISSING: Bulk: Rows must be a list with at least one row. Nothing was added.", result.ErrorMessage);
        Assert.Empty(client.Bulks);
    }

    /// <summary>More rows than MaxRows fails with the exact text and adds nothing.</summary>
    [Fact]
    public async Task Bulk_MoreRowsThanMaxRows_FailsWithTheExactText()
    {
        var (result, client) = await RunBulkAsync(BulkProperties(("MaxRows", "2")), "[{\"Invoice\":\"A\",\"Amount\":1},{\"Invoice\":\"B\",\"Amount\":1},{\"Invoice\":\"C\",\"Amount\":1}]");
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal("QUEUE_BULK_TOO_MANY_ROWS: Bulk: the list has 3 rows, more than Max rows (2). Nothing was added.", result.ErrorMessage);
        Assert.Empty(client.Bulks);
    }

    /// <summary>A MaxRows outside 1 to 500 is refused before anything is evaluated.</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("501")]
    [InlineData("many")]
    public async Task Bulk_BadMaxRows_IsRefused(string maxRows)
    {
        var (result, client) = await RunBulkAsync(BulkProperties(("MaxRows", maxRows)), "[{\"Invoice\":\"A\",\"Amount\":1}]");
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.StartsWith("QUEUE_REQUEST_INVALID:", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(client.Bulks);
    }

    /// <summary>A row with no value for a mapped field names the row position and the field, never a value, and nothing is sent.</summary>
    [Fact]
    public async Task Bulk_RowWithoutAValue_NamesTheRowAndField()
    {
        var (result, client) = await RunBulkAsync(BulkProperties(), "[{\"Invoice\":\"A\",\"Amount\":1},{\"Amount\":" + 2 + "}]");
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal("QUEUE_ROW_INVALID: Bulk: row 2 has no value for \"invoice\". Nothing was added.", result.ErrorMessage);
        using var output = JsonDocument.Parse(result.OutputPayloadJson!);
        Assert.Equal("QUEUE_ROW_INVALID", output.RootElement.GetProperty("errorCode").GetString());
        Assert.Equal(2, output.RootElement.GetProperty("row").GetInt32());
        Assert.Empty(client.Bulks);
    }

    /// <summary>A row that is not an object is a row error.</summary>
    [Fact]
    public async Task Bulk_RowThatIsNotAnObject_IsARowError()
    {
        var (result, _) = await RunBulkAsync(BulkProperties(), "[{\"Invoice\":\"A\",\"Amount\":1},5]");
        Assert.Equal("QUEUE_ROW_INVALID: Bulk: row 2 is not an object. Nothing was added.", result.ErrorMessage);
    }

    // ---------------------------------------------------------------- bulk call

    /// <summary>One call with every row, the step key nodeId#visit, the default skip, and the output counts; blank references become none.</summary>
    [Fact]
    public async Task Bulk_MakesOneCall_WithTheStepKey_AndReturnsTheCounts()
    {
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var client = new FakeClient { OnBulk = _ => new QueueDispatchBulkResponse(null, false, null, null, null, 2, 1, ids, false) };
        var (result, _) = await RunBulkAsync(BulkProperties(("BatchId", "b-7")), "[{\"Invoice\":\"A\",\"Amount\":1},{\"Invoice\":\"B\",\"Amount\":2}]", client, visit: 4);
        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var call = Assert.Single(client.Bulks);
        Assert.Equal("add1#4", call.NodeKey);
        Assert.Equal(Queue, call.QueueId);
        Assert.Equal("skip", call.OnDuplicate);
        Assert.Equal("b-7", call.BatchId);
        Assert.Equal(new[] { 1, 2 }, call.Items.Select(i => i.Row).ToArray());
        Assert.Equal("A", call.Items[0].Reference);
        using var output = JsonDocument.Parse(result.OutputPayloadJson!);
        Assert.Equal(2, output.RootElement.GetProperty("added").GetInt32());
        Assert.Equal(1, output.RootElement.GetProperty("skipped").GetInt32());
        Assert.Equal(2, output.RootElement.GetProperty("itemIds").GetArrayLength());
        Assert.False(output.RootElement.GetProperty("duplicate").GetBoolean());
        Assert.Equal("b-7", output.RootElement.GetProperty("batchId").GetString());
    }

    /// <summary>A replay of the same visit sends the same key and rows, and the server's replay answer comes out as duplicate true.</summary>
    [Fact]
    public async Task Bulk_ReplayOfTheSameVisit_SendsTheSameKey_AndReportsDuplicate()
    {
        var client = new FakeClient { OnBulk = r => new QueueDispatchBulkResponse(null, false, null, null, null, r.Items.Count, 0, r.Items.Select(_ => Guid.NewGuid()).ToList(), true) };
        const string rows = "[{\"Invoice\":\"A\",\"Amount\":1}]";
        var first = await RunBulkAsync(BulkProperties(), rows, client, visit: 2);
        var second = await RunBulkAsync(BulkProperties(), rows, client, visit: 2);
        Assert.Equal(2, client.Bulks.Count);
        Assert.Equal(client.Bulks[0].NodeKey, client.Bulks[1].NodeKey);
        Assert.Equal(client.Bulks[0].Items[0].ContentJson, client.Bulks[1].Items[0].ContentJson);
        Assert.True(JsonDocument.Parse(second.Result.OutputPayloadJson!).RootElement.GetProperty("duplicate").GetBoolean());
        Assert.Contains("replay", first.Result.OutputSummary, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Server answers map to stable codes with fixed plain text that says "work queue"; only QUEUE_UNAVAILABLE is transient; a row or field refusal keeps its row and field name.</summary>
    [Theory]
    [InlineData(QueueDispatchCodes.ReferenceExists, false)]
    [InlineData(QueueDispatchCodes.KeyReused, false)]
    [InlineData(QueueDispatchCodes.RunLimit, false)]
    [InlineData(QueueDispatchCodes.BacklogFull, false)]
    [InlineData(QueueDispatchCodes.QueueNotFound, false)]
    [InlineData(QueueDispatchCodes.DispatchDepth, false)]
    [InlineData(QueueDispatchCodes.SelfFeed, false)]
    [InlineData(QueueDispatchCodes.Unavailable, true)]
    public async Task Bulk_ServerCodes_MapToStableFailures(string code, bool transient)
    {
        var client = new FakeClient { OnBulk = _ => new QueueDispatchBulkResponse(code, transient, null, null, null, 0, 0, Array.Empty<Guid>(), false) };
        var (result, _) = await RunBulkAsync(BulkProperties(), "[{\"Invoice\":\"A\",\"Amount\":1}]", client);
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(transient ? NodeErrorCategory.Transient : NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.StartsWith(code + ": ", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(code, JsonDocument.Parse(result.OutputPayloadJson!).RootElement.GetProperty("errorCode").GetString());
    }

    /// <summary>A duplicate reference with OnDuplicate fail reads as a work queue sentence; the server's row refusal keeps the row number.</summary>
    [Fact]
    public async Task Bulk_FailOnDuplicate_AndServerRowRefusal_HaveWorkQueueTexts()
    {
        var dup = new FakeClient { OnBulk = _ => new QueueDispatchBulkResponse(QueueDispatchCodes.ReferenceExists, false, null, null, null, 0, 0, Array.Empty<Guid>(), false) };
        var (duplicate, _) = await RunBulkAsync(BulkProperties(("OnDuplicate", "fail")), "[{\"Invoice\":\"A\",\"Amount\":1}]", dup);
        Assert.Equal("fail", dup.Bulks.Single().OnDuplicate);
        Assert.Contains("work queue", duplicate.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Nothing was added", duplicate.ErrorMessage, StringComparison.Ordinal);

        var row = new FakeClient { OnBulk = _ => new QueueDispatchBulkResponse(QueueBulkBinding.RowInvalid, false, 1, null, "content_too_large", 0, 0, Array.Empty<Guid>(), false) };
        var (refused, _) = await RunBulkAsync(BulkProperties(), "[{\"Invoice\":\"A\",\"Amount\":1}]", row);
        Assert.Equal("QUEUE_ROW_INVALID: Bulk: row 1 is larger than one work queue item may be. Nothing was added.", refused.ErrorMessage);
    }

    /// <summary>A bad OnDuplicate value, a missing Rows or Content are refused with stable codes.</summary>
    [Fact]
    public async Task Bulk_BadOptions_AreRefusedBeforeTheCall()
    {
        var bad = await RunBulkAsync(BulkProperties(("OnDuplicate", "overwrite")), "[{\"Invoice\":\"A\",\"Amount\":1}]");
        Assert.StartsWith("QUEUE_REQUEST_INVALID:", bad.Result.ErrorMessage, StringComparison.Ordinal);
        var noRows = new Dictionary<string, string> { ["QueueId"] = Queue.ToString(), ["Mode"] = "bulk", ["Content"] = "{}" };
        var client = new FakeClient();
        var missing = await new AddToQueueNodeExecutor(client).ExecuteAsync(Context("queue.add_item", "add1", 1, noRows), CancellationToken.None);
        Assert.StartsWith("QUEUE_BULK_ROWS_MISSING:", missing.ErrorMessage, StringComparison.Ordinal);
        var unknown = new Dictionary<string, string> { ["QueueId"] = Queue.ToString(), ["Mode"] = "swarm", ["Content"] = "{}" };
        var refused = await new AddToQueueNodeExecutor(client).ExecuteAsync(Context("queue.add_item", "add1", 1, unknown), CancellationToken.None);
        Assert.StartsWith("QUEUE_REQUEST_INVALID:", refused.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(client.Bulks);
    }

    /// <summary>A literal list with no binding anywhere works too (the executor evaluates it with an empty scope).</summary>
    [Fact]
    public async Task Bulk_LiteralRows_WorkWithoutAnyBinding()
    {
        var client = new FakeClient();
        var properties = new Dictionary<string, string>
        {
            ["QueueId"] = Queue.ToString(),
            ["Mode"] = "bulk",
            ["Rows"] = "[{\"n\":1},{\"n\":2}]",
            ["Content"] = "{\"fixed\":true}",
        };
        var result = await new AddToQueueNodeExecutor(client).ExecuteAsync(Context("queue.add_item", "add1", 1, properties), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal(2, client.Bulks.Single().Items.Count);
    }

    // ---------------------------------------------------------------- reporting fields

    private const string AmountField = "[{\"name\":\"amount\",\"value\":\"{{item.Amount}}\",\"type\":\"number\"},{\"name\":\"note\",\"value\":\"{{item.Note}}\",\"type\":\"text\"}]";

    /// <summary>Typed fields are evaluated per row, sent with their type, and a number stays a number.</summary>
    [Fact]
    public async Task Bulk_ReportingFields_AreEvaluatedPerRow_AndTyped()
    {
        var (result, client) = await RunBulkAsync(BulkProperties(("ReportingFields", AmountField)), "[{\"Invoice\":\"A\",\"Amount\":12.5,\"Note\":\"ok\"}]");
        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        using var fields = JsonDocument.Parse(client.Bulks.Single().Items[0].FieldsJson);
        Assert.Equal("amount", fields.RootElement[0].GetProperty("name").GetString());
        Assert.Equal("number", fields.RootElement[0].GetProperty("type").GetString());
        Assert.Equal(12.5, fields.RootElement[0].GetProperty("value").GetDouble());
        Assert.Equal("ok", fields.RootElement[1].GetProperty("value").GetString());
    }

    /// <summary>A wrong type names the FIELD and the ROW, never the value, and nothing is sent.</summary>
    [Fact]
    public async Task Bulk_WrongFieldType_NamesTheFieldAndRow_NeverTheValue()
    {
        var rows = "[{\"Invoice\":\"A\",\"Amount\":1,\"Note\":\"ok\"},{\"Invoice\":\"B\",\"Amount\":\"" + SecretValue + "\",\"Note\":\"ok\"}]";
        var (result, client) = await RunBulkAsync(BulkProperties(("ReportingFields", AmountField)), rows);
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal("QUEUE_FIELD_INVALID: Bulk: row 2: the reporting field \"amount\" has the wrong type or is too long. Nothing was added.", result.ErrorMessage);
        Assert.DoesNotContain(SecretValue, result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretValue, result.OutputPayloadJson!, StringComparison.Ordinal);
        Assert.Empty(client.Bulks);
    }

    /// <summary>A date field accepts yyyy-MM-dd and refuses other text; a boolean must be a boolean.</summary>
    [Theory]
    [InlineData("date", "\"2026-11-28\"", true)]
    [InlineData("date", "\"28/11/2026\"", false)]
    [InlineData("boolean", "true", true)]
    [InlineData("boolean", "\"true\"", true)]
    [InlineData("boolean", "\"maybe\"", false)]
    [InlineData("number", "\"12.5\"", true)]
    [InlineData("number", "\"abc\"", false)]
    [InlineData("text", "5", false)]
    public async Task Single_FieldTypes_AreEnforced(string type, string valueJson, bool valid)
    {
        var client = new FakeClient();
        var list = "[{\"name\":\"f1\",\"value\":" + valueJson + ",\"type\":\"" + type + "\"}]";
        var properties = new Dictionary<string, string> { ["QueueId"] = Queue.ToString(), ["Content"] = "{\"a\":1}", ["ReportingFields"] = list };
        var result = await new AddToQueueNodeExecutor(client).ExecuteAsync(Context("queue.add_item", "add1", 1, properties), CancellationToken.None);
        Assert.Equal(valid ? NodeExecutionStatus.Succeeded : NodeExecutionStatus.Failed, result.Status);
        if (!valid)
        {
            Assert.Equal("QUEUE_FIELD_INVALID: The reporting field \"f1\" has the wrong type or is too long.", result.ErrorMessage);
            Assert.Empty(client.Adds);
        }
    }

    /// <summary>More than 30 fields, repeated names and unsafe names are refused without echoing the name.</summary>
    [Fact]
    public async Task Single_TooManyDuplicateOrUnsafeFields_AreRefused()
    {
        var client = new FakeClient();
        var many = "[" + string.Join(",", Enumerable.Range(0, 31).Select(i => "{\"name\":\"f" + i + "\",\"value\":1,\"type\":\"number\"}")) + "]";
        var duplicate = "[{\"name\":\"a\",\"value\":1,\"type\":\"number\"},{\"name\":\"A\",\"value\":2,\"type\":\"number\"}]";
        var unsafeName = "[{\"name\":\"bad name!\",\"value\":1,\"type\":\"number\"}]";
        foreach (var list in new[] { many, duplicate, unsafeName })
        {
            var properties = new Dictionary<string, string> { ["QueueId"] = Queue.ToString(), ["Content"] = "{\"a\":1}", ["ReportingFields"] = list };
            var result = await new AddToQueueNodeExecutor(client).ExecuteAsync(Context("queue.add_item", "add1", 1, properties), CancellationToken.None);
            Assert.Equal(NodeExecutionStatus.Failed, result.Status);
            Assert.StartsWith("QUEUE_FIELD_INVALID:", result.ErrorMessage, StringComparison.Ordinal);
            Assert.DoesNotContain("bad name", result.ErrorMessage, StringComparison.Ordinal);
        }

        Assert.Empty(client.Adds);
    }

    /// <summary>Single mode sends the fields on the add request, and text values are redacted with the shared filter before sending.</summary>
    [Fact]
    public async Task Single_SendsFields_AndRedactsText()
    {
        var client = new FakeClient();
        var properties = new Dictionary<string, string>
        {
            ["QueueId"] = Queue.ToString(),
            ["Content"] = "{\"a\":1}",
            ["ReportingFields"] = "[{\"name\":\"memo\",\"value\":\"{{input.memo}}\",\"type\":\"text\"},{\"name\":\"n\",\"value\":3,\"type\":\"number\"}]",
        };
        var scope = new BindingScope("{\"memo\":\"pay " + SecretValue + " now\"}", new Dictionary<string, RetainedOutput>(), new Dictionary<string, AssetBindingValue>(), null);
        Assert.True(NodeBindings.TryResolveForNode("queue.add_item", properties, scope, out var resolved, out _, out var error), error);
        var result = await new AddToQueueNodeExecutor(client, new MaskingFilter()).ExecuteAsync(Context("queue.add_item", "add1", 1, resolved), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var sent = client.Adds.Single().FieldsJson!;
        Assert.DoesNotContain(SecretValue, sent, StringComparison.Ordinal);
        Assert.Contains("pay [REDACTED] now", sent, StringComparison.Ordinal);
        using var fields = JsonDocument.Parse(sent);
        Assert.Equal(3, fields.RootElement[1].GetProperty("value").GetInt32());
    }

    /// <summary>A CSV-style bulk (every row value is text) fills number, boolean and date fields and sends the typed values (owner fix 2).</summary>
    [Fact]
    public async Task Bulk_CsvTextColumns_FlowIntoTypedFields()
    {
        var list = "[{\"name\":\"amount\",\"value\":\"{{item.Amount}}\",\"type\":\"number\"},{\"name\":\"paid\",\"value\":\"{{item.Paid}}\",\"type\":\"boolean\"},{\"name\":\"due\",\"value\":\"{{item.Due}}\",\"type\":\"date\"}]";
        var (result, client) = await RunBulkAsync(BulkProperties(("ReportingFields", list)), "[{\"Invoice\":\"A\",\"Amount\":\"12.5\",\"Paid\":\"Yes\",\"Due\":\"2026-12-01\"},{\"Invoice\":\"B\",\"Amount\":\"-3\",\"Paid\":\"false\",\"Due\":\"2026-12-02\"}]");
        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        using var first = JsonDocument.Parse(client.Bulks.Single().Items[0].FieldsJson);
        Assert.Equal(12.5, first.RootElement[0].GetProperty("value").GetDouble());
        Assert.Equal(JsonValueKind.True, first.RootElement[1].GetProperty("value").ValueKind);
        using var second = JsonDocument.Parse(client.Bulks.Single().Items[1].FieldsJson);
        Assert.Equal(-3, second.RootElement[0].GetProperty("value").GetDouble());
        Assert.Equal(JsonValueKind.False, second.RootElement[1].GetProperty("value").ValueKind);
    }

    /// <summary>A bulk text cell that cannot be read as its type still fails naming the field and row.</summary>
    [Fact]
    public async Task Bulk_CsvTextThatCannotBeRead_StillNamesFieldAndRow()
    {
        var (result, client) = await RunBulkAsync(BulkProperties(("ReportingFields", AmountField)), "[{\"Invoice\":\"A\",\"Amount\":\"1\",\"Note\":\"ok\"},{\"Invoice\":\"B\",\"Amount\":\"n/a\",\"Note\":\"ok\"}]");
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal("QUEUE_FIELD_INVALID: Bulk: row 2: the reporting field \"amount\" has the wrong type or is too long. Nothing was added.", result.ErrorMessage);
        Assert.Empty(client.Bulks);
    }

    /// <summary>Queue item data keeps an email address and still masks a bearer token and an API key (owner decision 2026-11-29): the secrets-only filter wins over the full one.</summary>
    [Fact]
    public async Task Single_Fields_KeepEmail_ButMaskSecrets()
    {
        var client = new FakeClient();
        var properties = new Dictionary<string, string>
        {
            ["QueueId"] = Queue.ToString(),
            ["Content"] = "{\"a\":1}",
            ["ReportingFields"] = "[{\"name\":\"contact\",\"value\":\"ann.lee@example.com\",\"type\":\"text\"},{\"name\":\"auth\",\"value\":\"Authorization: Bearer abcdefghijklmnop1234\",\"type\":\"text\"},{\"name\":\"key\",\"value\":\"use sk-abcdefghijklmnopqrstuvwx now\",\"type\":\"text\"}]",
        };
        var result = await new AddToQueueNodeExecutor(client, new AgentPlatform.Observability.Application.Services.DefaultRedactionFilter(), new AgentPlatform.Observability.Application.Services.SecretsOnlyRedactionFilter())
            .ExecuteAsync(Context("queue.add_item", "add1", 1, properties), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var sent = client.Adds.Single().FieldsJson!;
        Assert.Contains("ann.lee@example.com", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("REDACTED_EMAIL", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("abcdefghijklmnop1234", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-abcdefghijklmnopqrstuvwx", sent, StringComparison.Ordinal);
    }

    /// <summary>An End step keeps an email in its reporting fields and still masks a token there, while its error message keeps the full filter (email masked).</summary>
    [Fact]
    public async Task End_Fields_KeepEmail_ButErrorMessageUsesTheFullFilter()
    {
        var properties = new Dictionary<string, string>
        {
            ["Outcome"] = "Failed",
            ["ReportingFields"] = "[{\"name\":\"contact\",\"value\":\"ann.lee@example.com\",\"type\":\"text\"},{\"name\":\"tok\",\"value\":\"token=abcdefghijklmnop1234\",\"type\":\"text\"}]",
            ["ErrorMessage"] = "Ask ann.lee@example.com",
        };
        var result = await new TerminalNodeExecutor(new AgentPlatform.Observability.Application.Services.DefaultRedactionFilter(), new AgentPlatform.Observability.Application.Services.SecretsOnlyRedactionFilter())
            .ExecuteAsync(Context("terminal", "end", 1, properties), CancellationToken.None);
        var output = result.OutputPayloadJson!;
        using var document = JsonDocument.Parse(output);
        Assert.Equal("ann.lee@example.com", document.RootElement.GetProperty("queueItemFields").GetProperty("contact").GetString());
        Assert.DoesNotContain("abcdefghijklmnop1234", output, StringComparison.Ordinal);
        Assert.Contains("[REDACTED_EMAIL]", document.RootElement.GetProperty("queueFailure").GetProperty("errorMessage").GetString(), StringComparison.Ordinal);
    }

    /// <summary>Redaction also applies to bulk rows.</summary>
    [Fact]
    public async Task Bulk_RedactsReportingText()
    {
        var properties = BulkProperties(("ReportingFields", "[{\"name\":\"note\",\"value\":\"{{item.Note}}\",\"type\":\"text\"}]"));
        var (result, client) = await RunBulkAsync(properties, "[{\"Invoice\":\"A\",\"Amount\":1,\"Note\":\"" + SecretValue + "\"}]", filter: new MaskingFilter());
        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.DoesNotContain(SecretValue, client.Bulks.Single().Items[0].FieldsJson, StringComparison.Ordinal);
    }

    /// <summary>QueueId is never bindable and the new keys that are bindable are exactly the descriptor's.</summary>
    [Fact]
    public void Bindings_NewKeys_AreBindable_ButQueueIdIsNot()
    {
        Assert.Contains("Rows", NodeBindings.BindableKeys("queue.add_item"));
        Assert.Contains("ReportingFields", NodeBindings.BindableKeys("queue.add_item"));
        Assert.DoesNotContain("QueueId", NodeBindings.BindableKeys("queue.add_item"));
        Assert.DoesNotContain("Mode", NodeBindings.BindableKeys("queue.add_item"));
        Assert.DoesNotContain("OnDuplicate", NodeBindings.BindableKeys("queue.add_item"));
        Assert.DoesNotContain("MaxRows", NodeBindings.BindableKeys("queue.add_item"));
        Assert.DoesNotContain("ReasonCode", NodeBindings.BindableKeys("terminal"));
    }

    /// <summary>The graph's references include the nodes read by Rows and by the reporting field values, so the orchestrator retains those outputs.</summary>
    [Fact]
    public void CollectReferences_FindsRowsAndFieldValueReferences()
    {
        var nodes = new List<(string, IReadOnlyDictionary<string, string>)>
        {
            ("queue.add_item", BulkProperties(("ReportingFields", "[{\"name\":\"x\",\"value\":\"{{nodes.other.output.x}}\",\"type\":\"text\"}]"))),
            ("terminal", new Dictionary<string, string> { ["ReportingFields"] = "[{\"name\":\"y\",\"value\":\"{{nodes.third.output.y}}\",\"type\":\"text\"}]", ["ErrorMessage"] = "{{nodes.fourth.output.m}}" }),
        };
        NodeBindings.CollectReferences(nodes, out var nodeIds, out _);
        Assert.Contains("read", nodeIds);
        Assert.Contains("other", nodeIds);
        Assert.Contains("third", nodeIds);
        Assert.Contains("fourth", nodeIds);
    }

    // ---------------------------------------------------------------- End step

    private static async Task<NodeResult> EndAsync(Dictionary<string, string> properties, IRedactionFilter? filter = null) =>
        await new TerminalNodeExecutor(filter).ExecuteAsync(Context("terminal", "end", 1, properties, "{\"result\":{\"agent\":true}}"), CancellationToken.None);

    /// <summary>A Succeeded end with fields and a result outputs both, typed, and nothing else.</summary>
    [Fact]
    public async Task End_Succeeded_WithFieldsAndResult()
    {
        var result = await EndAsync(new Dictionary<string, string>
        {
            ["Result"] = "{\"entry\":\"E1\"}",
            ["ReportingFields"] = "[{\"name\":\"invoice\",\"value\":\"INV-7\",\"type\":\"text\"},{\"name\":\"amount\",\"value\":12.5,\"type\":\"number\"},{\"name\":\"late\",\"value\":false,\"type\":\"boolean\"},{\"name\":\"due\",\"value\":\"2026-12-01\",\"type\":\"date\"}]",
        });
        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal("{\"queueDeclared\":true,\"queueItemResult\":{\"entry\":\"E1\"},\"queueItemFields\":{\"invoice\":\"INV-7\",\"amount\":12.5,\"late\":false,\"due\":\"2026-12-01\"}}", result.OutputPayloadJson);
    }

    /// <summary>A Failed end with a reason code and message outputs the Business failure plus the fields and result; it is still Failed with no error category (run-failure logic untouched).</summary>
    [Fact]
    public async Task End_Failed_WithReasonAndMessage_ProducesQueueFailure_AndFieldsAndResult()
    {
        var result = await EndAsync(new Dictionary<string, string>
        {
            ["Outcome"] = "Failed",
            ["ReasonCode"] = "TOTAL_MISMATCH",
            ["ErrorMessage"] = "Total does not match the order",
            ["Result"] = "{\"seen\":1}",
            ["ReportingFields"] = "[{\"name\":\"invoice\",\"value\":\"INV-9\",\"type\":\"text\"}]",
        });
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Null(result.ErrorCategory);
        Assert.Null(result.ErrorMessage);
        Assert.Equal("{\"queueDeclared\":true,\"queueItemResult\":{\"seen\":1},\"queueItemFields\":{\"invoice\":\"INV-9\"},\"queueFailure\":{\"reasonCode\":\"TOTAL_MISMATCH\",\"errorMessage\":\"Total does not match the order\"}}", result.OutputPayloadJson);
    }

    /// <summary>Only a message gives the default reason code BUSINESS_FAILED; only a code gives the code without a message.</summary>
    [Fact]
    public async Task End_Failed_DefaultReasonCode_WhenOnlyAMessageIsSet()
    {
        var onlyMessage = await EndAsync(new Dictionary<string, string> { ["Outcome"] = "Failed", ["ErrorMessage"] = "Stopped on purpose" });
        Assert.Equal("{\"queueDeclared\":true,\"queueFailure\":{\"reasonCode\":\"BUSINESS_FAILED\",\"errorMessage\":\"Stopped on purpose\"}}", onlyMessage.OutputPayloadJson);
        var onlyCode = await EndAsync(new Dictionary<string, string> { ["Outcome"] = "Failed", ["ReasonCode"] = "NO_PO" });
        Assert.Equal("{\"queueDeclared\":true,\"queueFailure\":{\"reasonCode\":\"NO_PO\"}}", onlyCode.OutputPayloadJson);
    }

    /// <summary>A Succeeded end ignores ReasonCode and ErrorMessage (no queueFailure), and a plain Failed end now declares its failure (owner fix B: the Business signal), dropping the previous output.</summary>
    [Fact]
    public async Task End_Succeeded_IgnoresReason_AndPlainFailedDeclaresBusinessFailure()
    {
        var succeeded = await EndAsync(new Dictionary<string, string> { ["ReasonCode"] = "X", ["ErrorMessage"] = "m" });
        Assert.Equal("{\"result\":{\"agent\":true}}", succeeded.OutputPayloadJson);
        var failed = await EndAsync(new Dictionary<string, string> { ["Outcome"] = "Failed" });
        Assert.Equal(NodeExecutionStatus.Failed, failed.Status);
        Assert.Equal("{\"queueDeclared\":true,\"queueFailure\":{\"reasonCode\":\"BUSINESS_FAILED\"}}", failed.OutputPayloadJson);
    }

    /// <summary>A reason code that is not 1 to 50 capitals, digits or underscores fails the step without echoing it.</summary>
    [Theory]
    [InlineData("lower_case")]
    [InlineData("HAS SPACE")]
    [InlineData("TOO_LONG_0123456789_0123456789_0123456789_0123456789_X")]
    [InlineData("DASH-ED")]
    public async Task End_BadReasonCode_FailsTheStep(string code)
    {
        var result = await EndAsync(new Dictionary<string, string> { ["Outcome"] = "Failed", ["ReasonCode"] = code });
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.DoesNotContain(code, result.ErrorMessage!, StringComparison.Ordinal);
    }

    /// <summary>The error message is redacted and cut at 500 characters.</summary>
    [Fact]
    public async Task End_ErrorMessage_IsRedacted_AndCut()
    {
        var redacted = await EndAsync(new Dictionary<string, string> { ["Outcome"] = "Failed", ["ErrorMessage"] = "bad key " + SecretValue }, new MaskingFilter());
        Assert.DoesNotContain(SecretValue, redacted.OutputPayloadJson!, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", redacted.OutputPayloadJson!, StringComparison.Ordinal);
        var cut = await EndAsync(new Dictionary<string, string> { ["Outcome"] = "Failed", ["ErrorMessage"] = new string('x', 900) });
        using var document = JsonDocument.Parse(cut.OutputPayloadJson!);
        Assert.Equal(500, document.RootElement.GetProperty("queueFailure").GetProperty("errorMessage").GetString()!.Length);
    }

    /// <summary>End step field typing: a wrong type fails the step naming the field only (for a Succeeded and a Failed end), and redaction applies to text.</summary>
    [Theory]
    [InlineData("Succeeded")]
    [InlineData("Failed")]
    public async Task End_FieldTypeErrors_NameTheFieldNotTheValue(string outcome)
    {
        var result = await EndAsync(new Dictionary<string, string>
        {
            ["Outcome"] = outcome,
            ["ReportingFields"] = "[{\"name\":\"amount\",\"value\":\"" + SecretValue + "\",\"type\":\"number\"}]",
        });
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Equal("The End step's reporting field \"amount\" has the wrong type or is too long.", result.ErrorMessage);
        Assert.DoesNotContain(SecretValue, result.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretValue, result.OutputPayloadJson ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>The End step's binding resolution: bound fields and the error message resolve beside the authored text; the reason code is never bound.</summary>
    [Fact]
    public async Task End_Bindings_ResolveFieldsAndMessage()
    {
        var properties = new Dictionary<string, string>
        {
            ["Outcome"] = "Failed",
            ["ReasonCode"] = "CHECK_FAILED",
            ["ErrorMessage"] = "Invoice {{nodes.check.output.invoice}} failed",
            ["ReportingFields"] = "[{\"name\":\"invoice\",\"value\":\"{{nodes.check.output.invoice}}\",\"type\":\"text\"},{\"name\":\"total\",\"value\":\"{{nodes.check.output.total}}\",\"type\":\"number\"}]",
        };
        var scope = new BindingScope(null, new Dictionary<string, RetainedOutput> { ["check"] = new RetainedOutput("{\"invoice\":\"INV-1\",\"total\":42}", false, 10) }, new Dictionary<string, AssetBindingValue>(), null);
        Assert.True(NodeBindings.TryResolveForNode("terminal", properties, scope, out var resolved, out _, out var error), error);
        var result = await new TerminalNodeExecutor().ExecuteAsync(Context("terminal", "end", 1, resolved), CancellationToken.None);
        Assert.Equal("{\"queueDeclared\":true,\"queueItemFields\":{\"invoice\":\"INV-1\",\"total\":42},\"queueFailure\":{\"reasonCode\":\"CHECK_FAILED\",\"errorMessage\":\"Invoice INV-1 failed\"}}", result.OutputPayloadJson);

        // An unresolved field binding at the orchestrator is a clear failure naming the field, never a blank.
        var missingScope = new BindingScope(null, new Dictionary<string, RetainedOutput>(), new Dictionary<string, AssetBindingValue>(), null);
        Assert.False(NodeBindings.TryResolveForNode("terminal", properties, missingScope, out _, out _, out var missingError));
        Assert.DoesNotContain("INV-1", missingError, StringComparison.Ordinal);
    }
}
