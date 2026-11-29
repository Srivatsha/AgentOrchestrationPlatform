// File: QueueStepNodeExecutorTests.cs
// Unit tests of the queue dispatch steps on the Runner side (build-queue-dispatch): the Add to queue executor (step key from the node id and the visit count, one call, replay-safe key,
// stable failure codes with fixed text, only QUEUE_UNAVAILABLE transient, QueueId never bindable), the Read queue items executor (filters, SinceHours to a lower bound, fail versus
// takeFirst, the output envelope with untrusted true, the 256 KiB cap), the End step's declared Result (output queueItemResult, failed outcome untouched) and the bindings of the
// queue steps (Content and Result are JSON mappings resolved beside the authored text; QueueId stays literal). A recording fake stands in for the Platform API here; the real client and
// the real routes are exercised end to end in AgentPlatform.PlatformApi.Tests (QueueDispatchEndToEndHostTests).

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.QueuesService.Domain.Dispatch;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Unit;

/// <summary>Queue step executors, the terminal Result and the queue step bindings.</summary>
public sealed class QueueStepNodeExecutorTests
{
    private static readonly Guid Run = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Queue = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000002");

    private sealed class FakeClient : IQueueDispatchClient
    {
        public List<(Guid Tenant, Guid Run, QueueDispatchAddRequest Request)> Adds { get; } = new();

        public List<(Guid Tenant, Guid Run, QueueDispatchReadRequest Request)> Reads { get; } = new();

        public List<(Guid Tenant, Guid Run, QueueDispatchBulkRequest Request)> Bulks { get; } = new();

        public Func<QueueDispatchBulkRequest, QueueDispatchBulkResponse> OnBulk { get; set; } = r => new QueueDispatchBulkResponse(null, false, null, null, null, r.Items.Count, 0, r.Items.Select(_ => Guid.NewGuid()).ToList(), false);

        public Func<QueueDispatchAddRequest, QueueDispatchAddResponse> OnAdd { get; set; } = _ => new QueueDispatchAddResponse(null, false, Guid.Parse("cccccccc-0000-4000-8000-000000000003"), false);

        public Func<QueueDispatchReadRequest, QueueDispatchReadResponse> OnRead { get; set; } = _ => new QueueDispatchReadResponse(null, false, false, "[]");

        public Task<QueueDispatchAddResponse> AddAsync(Guid tenantId, Guid runId, QueueDispatchAddRequest request, CancellationToken cancellationToken)
        {
            Adds.Add((tenantId, runId, request));
            return Task.FromResult(OnAdd(request));
        }

        public Task<QueueDispatchBulkResponse> AddBulkAsync(Guid tenantId, Guid runId, QueueDispatchBulkRequest request, CancellationToken cancellationToken)
        {
            Bulks.Add((tenantId, runId, request));
            return Task.FromResult(OnBulk(request));
        }

        public Task<QueueDispatchReadResponse> ReadAsync(Guid tenantId, Guid runId, QueueDispatchReadRequest request, CancellationToken cancellationToken)
        {
            Reads.Add((tenantId, runId, request));
            return Task.FromResult(OnRead(request));
        }
    }

    private static NodeContext Context(string type, string nodeId, int visit, params (string Key, string Value)[] properties) =>
        new(Run, Tenant, nodeId, type, properties.ToDictionary(p => p.Key, p => p.Value), NodeVisitCount: visit, PreviousOutputPayloadJson: null, ExternalEventPayloadJson: null);

    // ---------------------------------------------------------------- Add to queue

    /// <summary>The step key is "nodeId#visit", the tenant and run come from the context, blank reference and batch become null, and the output names the item.</summary>
    [Fact]
    public async Task Add_BuildsTheStepKeyFromTheVisitCount_AndReturnsTheItem()
    {
        var client = new FakeClient();
        var executor = new AddToQueueNodeExecutor(client);
        var result = await executor.ExecuteAsync(Context(AddToQueueNodeExecutor.NodeType, "add1", 7,
            ("QueueId", Queue.ToString()), ("Content", "{\"a\":1}"), ("Reference", "  "), ("BatchId", "b-1")), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var call = Assert.Single(client.Adds);
        Assert.Equal(Tenant, call.Tenant);
        Assert.Equal(Run, call.Run);
        Assert.Equal("add1#7", call.Request.NodeKey);
        Assert.Equal(Queue, call.Request.QueueId);
        Assert.Null(call.Request.Reference);
        Assert.Equal("b-1", call.Request.BatchId);
        Assert.Equal("{\"a\":1}", call.Request.ContentJson);
        var output = JsonDocument.Parse(result.OutputPayloadJson!).RootElement;
        Assert.Equal("cccccccc-0000-4000-8000-000000000003", output.GetProperty("itemId").GetString());
        Assert.False(output.GetProperty("duplicate").GetBoolean());
        Assert.Equal(JsonValueKind.Null, output.GetProperty("reference").ValueKind);
    }

    /// <summary>A replay of the same activity (same visit) sends the SAME key; the next visit sends a different one, so each iteration has its own key.</summary>
    [Fact]
    public async Task Add_ReplayOfTheSameVisitSendsTheSameKey_AndTheNextVisitANewOne()
    {
        var client = new FakeClient();
        var executor = new AddToQueueNodeExecutor(client);
        var props = new[] { ("QueueId", Queue.ToString()), ("Content", "{\"a\":1}") };
        await executor.ExecuteAsync(Context(AddToQueueNodeExecutor.NodeType, "add1", 3, props), CancellationToken.None);
        await executor.ExecuteAsync(Context(AddToQueueNodeExecutor.NodeType, "add1", 3, props), CancellationToken.None);
        await executor.ExecuteAsync(Context(AddToQueueNodeExecutor.NodeType, "add1", 4, props), CancellationToken.None);
        Assert.Equal(new[] { "add1#3", "add1#3", "add1#4" }, client.Adds.Select(a => a.Request.NodeKey));
    }

    /// <summary>A bad option is a Validation failure with its stable code and fixed text, no call is made, and no property value is echoed.</summary>
    [Theory]
    [InlineData("not-a-guid", "{\"a\":1}", null, QueueDispatchCodes.RequestInvalid)]
    [InlineData("00000000-0000-0000-0000-000000000000", "{\"a\":1}", null, QueueDispatchCodes.RequestInvalid)]
    [InlineData("q", "[1]", null, QueueDispatchCodes.ContentInvalid)]
    [InlineData("q", "{\"a\":1,\"a\":2}", null, QueueDispatchCodes.ContentInvalid)]
    [InlineData("q", "{\"a\":\"{{input.x}}\"}", null, QueueDispatchCodes.ContentInvalid)]
    [InlineData("q", "{\"a\":1}", "bad‮reference", QueueDispatchCodes.RequestInvalid)]
    public async Task Add_BadOptions_AreValidationFailures_WithFixedText(string queue, string content, string? reference, string code)
    {
        var client = new FakeClient();
        var properties = new List<(string, string)> { ("QueueId", queue == "q" ? Queue.ToString() : queue), ("Content", content) };
        if (reference is not null)
        {
            properties.Add(("Reference", reference));
        }

        var result = await new AddToQueueNodeExecutor(client).ExecuteAsync(Context(AddToQueueNodeExecutor.NodeType, "add1", 1, properties.ToArray()), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Equal($"{code}: {QueueDispatchCodes.FixedText(code)}", result.ErrorMessage);
        Assert.Empty(client.Adds);
        Assert.DoesNotContain("reference", result.ErrorMessage!.Replace("an item of this queue already uses this reference", string.Empty, StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A node id with a character outside the key grammar is refused before the call.</summary>
    [Fact]
    public async Task Add_NodeIdOutsideTheKeyGrammar_IsRefusedBeforeTheCall()
    {
        var client = new FakeClient();
        var result = await new AddToQueueNodeExecutor(client).ExecuteAsync(Context(AddToQueueNodeExecutor.NodeType, "add one", 1, ("QueueId", Queue.ToString()), ("Content", "{}")), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Empty(client.Adds);
    }

    /// <summary>Every refusal code maps to its fixed text, only QUEUE_UNAVAILABLE is Transient, and the code is also in the output.</summary>
    [Fact]
    public async Task Add_FailureCodes_AreStable_AndOnlyUnavailableIsTransient()
    {
        foreach (var code in QueueDispatchCodes.All)
        {
            var client = new FakeClient { OnAdd = _ => new QueueDispatchAddResponse(code, code == QueueDispatchCodes.Unavailable, null, false) };
            var result = await new AddToQueueNodeExecutor(client).ExecuteAsync(Context(AddToQueueNodeExecutor.NodeType, "add1", 1, ("QueueId", Queue.ToString()), ("Content", "{}")), CancellationToken.None);
            Assert.Equal(NodeExecutionStatus.Failed, result.Status);
            Assert.Equal(code == QueueDispatchCodes.Unavailable ? NodeErrorCategory.Transient : NodeErrorCategory.Validation, result.ErrorCategory);
            Assert.Equal($"{code}: {QueueDispatchCodes.FixedText(code)}", result.ErrorMessage);
            Assert.Equal(code, JsonDocument.Parse(result.OutputPayloadJson!).RootElement.GetProperty("errorCode").GetString());
        }
    }

    /// <summary>Every code has its own non-generic fixed text, and none contains a placeholder or a value.</summary>
    [Fact]
    public void EveryCode_HasFixedText()
    {
        var generic = QueueDispatchCodes.FixedText("NOT_A_CODE");
        foreach (var code in QueueDispatchCodes.All)
        {
            var text = QueueDispatchCodes.FixedText(code);
            Assert.NotEqual(generic, text);
            Assert.DoesNotContain("{", text, StringComparison.Ordinal);
        }

        Assert.Equal(QueueDispatchCodes.All.Count, QueueDispatchCodes.All.Distinct().Count());
    }

    // ---------------------------------------------------------------- Read queue items

    /// <summary>The read step passes the filters, this node's id and the pinned queue; SinceHours becomes an absolute lower bound; the output says untrusted and counts.</summary>
    [Fact]
    public async Task Read_PassesFilters_TurnsSinceHoursIntoALowerBound_AndWrapsTheItems()
    {
        var now = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        var client = new FakeClient { OnRead = _ => new QueueDispatchReadResponse(null, false, false, "[{\"itemId\":\"x\",\"status\":\"Failed\"},{\"itemId\":\"y\",\"status\":\"Failed\"}]") };
        var executor = new ReadQueueItemsNodeExecutor(client, new FixedClock(now));
        var result = await executor.ExecuteAsync(Context(ReadQueueItemsNodeExecutor.NodeType, "read1", 1,
            ("QueueId", Queue.ToString()), ("Status", "Failed"), ("BatchId", "b9"), ("SinceHours", "24"), ("MaxItems", "50"), ("IncludeContent", "true")), CancellationToken.None);

        var request = Assert.Single(client.Reads).Request;
        Assert.Equal("read1", request.NodeId);
        Assert.Equal(Queue, request.QueueId);
        Assert.Equal("Failed", request.Status);
        Assert.Equal("b9", request.BatchId);
        Assert.Equal(now.UtcDateTime.AddHours(-24), request.CreatedFrom);
        Assert.Equal(50, request.MaxItems);
        Assert.True(request.IncludeContent);
        var output = JsonDocument.Parse(result.OutputPayloadJson!).RootElement;
        Assert.True(output.GetProperty("untrusted").GetBoolean());
        Assert.Equal(2, output.GetProperty("count").GetInt32());
        Assert.False(output.GetProperty("truncated").GetBoolean());
        Assert.Equal(2, output.GetProperty("items").GetArrayLength());
    }

    /// <summary>"any" and blank status mean any, defaults are 100 items, no content, fail on more; bad options are refused with QUEUE_REQUEST_INVALID before any call.</summary>
    [Theory]
    [InlineData("Status", "Bogus")]
    [InlineData("MaxItems", "0")]
    [InlineData("MaxItems", "501")]
    [InlineData("SinceHours", "721")]
    [InlineData("IfMoreItems", "maybe")]
    [InlineData("IncludeContent", "yes")]
    [InlineData("CreatedFrom", "2026-11-28T10:00:00")]
    [InlineData("CreatedFrom", "yesterday")]
    public async Task Read_BadOptions_AreRefusedBeforeTheCall(string key, string value)
    {
        var client = new FakeClient();
        var result = await new ReadQueueItemsNodeExecutor(client).ExecuteAsync(Context(ReadQueueItemsNodeExecutor.NodeType, "read1", 1, ("QueueId", Queue.ToString()), (key, value)), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Empty(client.Reads);

        var ok = new FakeClient();
        await new ReadQueueItemsNodeExecutor(ok).ExecuteAsync(Context(ReadQueueItemsNodeExecutor.NodeType, "read1", 1, ("QueueId", Queue.ToString()), ("Status", "any")), CancellationToken.None);
        var defaults = Assert.Single(ok.Reads).Request;
        Assert.Null(defaults.Status);
        Assert.Equal(100, defaults.MaxItems);
        Assert.False(defaults.IncludeContent);
    }

    /// <summary>SinceHours and CreatedFrom together are refused; CreatedFrom after CreatedTo is refused.</summary>
    [Fact]
    public async Task Read_ConflictingTimeBounds_AreRefused()
    {
        var client = new FakeClient();
        var executor = new ReadQueueItemsNodeExecutor(client);
        var both = await executor.ExecuteAsync(Context(ReadQueueItemsNodeExecutor.NodeType, "read1", 1, ("QueueId", Queue.ToString()), ("SinceHours", "5"), ("CreatedFrom", "2026-11-28T00:00:00Z")), CancellationToken.None);
        var reversed = await executor.ExecuteAsync(Context(ReadQueueItemsNodeExecutor.NodeType, "read1", 1, ("QueueId", Queue.ToString()), ("CreatedFrom", "2026-11-29T00:00:00Z"), ("CreatedTo", "2026-11-28T00:00:00Z")), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Failed, both.Status);
        Assert.Equal(NodeExecutionStatus.Failed, reversed.Status);
        Assert.Empty(client.Reads);
    }

    /// <summary>More matching items than MaxItems fails with QUEUE_READ_TOO_MANY by default and keeps the first items with truncated true under takeFirst.</summary>
    [Fact]
    public async Task Read_MoreItemsThanMax_FailsOrTakesTheFirst()
    {
        var client = new FakeClient { OnRead = _ => new QueueDispatchReadResponse(null, false, true, "[{\"itemId\":\"x\"}]") };
        var fail = await new ReadQueueItemsNodeExecutor(client).ExecuteAsync(Context(ReadQueueItemsNodeExecutor.NodeType, "read1", 1, ("QueueId", Queue.ToString()), ("MaxItems", "1")), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Failed, fail.Status);
        Assert.StartsWith(QueueDispatchCodes.ReadTooMany, fail.ErrorMessage, StringComparison.Ordinal);

        var take = await new ReadQueueItemsNodeExecutor(client).ExecuteAsync(Context(ReadQueueItemsNodeExecutor.NodeType, "read1", 1, ("QueueId", Queue.ToString()), ("MaxItems", "1"), ("IfMoreItems", "takeFirst")), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, take.Status);
        Assert.True(JsonDocument.Parse(take.OutputPayloadJson!).RootElement.GetProperty("truncated").GetBoolean());
    }

    /// <summary>An output over 256 KiB is refused with QUEUE_READ_TOO_LARGE rather than cut short; a transient server failure is Transient.</summary>
    [Fact]
    public async Task Read_OversizeOutput_IsRefused_AndUnavailableIsTransient()
    {
        var big = "[{\"x\":\"" + new string('a', 300 * 1024) + "\"}]";
        var client = new FakeClient { OnRead = _ => new QueueDispatchReadResponse(null, false, false, big) };
        var result = await new ReadQueueItemsNodeExecutor(client).ExecuteAsync(Context(ReadQueueItemsNodeExecutor.NodeType, "read1", 1, ("QueueId", Queue.ToString())), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.StartsWith(QueueDispatchCodes.ReadTooLarge, result.ErrorMessage, StringComparison.Ordinal);

        client.OnRead = _ => new QueueDispatchReadResponse(QueueDispatchCodes.Unavailable, true, false, null);
        var transient = await new ReadQueueItemsNodeExecutor(client).ExecuteAsync(Context(ReadQueueItemsNodeExecutor.NodeType, "read1", 1, ("QueueId", Queue.ToString())), CancellationToken.None);
        Assert.Equal(NodeErrorCategory.Transient, transient.ErrorCategory);
    }

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedClock(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    // ---------------------------------------------------------------- terminal Result

    /// <summary>With Result set the output is exactly { queueItemResult: {...} } for a success and a Failed end alike; without it the previous output passes through unchanged.</summary>
    [Fact]
    public async Task Terminal_Result_BecomesQueueItemResult_OnlyOnSuccess()
    {
        var executor = new TerminalNodeExecutor();
        NodeContext Ctx(params (string, string)[] props) => new(Run, Tenant, "end", "terminal", props.ToDictionary(p => p.Item1, p => p.Item2), 1, "{\"result\":{\"agent\":true}}", null);

        var declared = await executor.ExecuteAsync(Ctx(("Result", "{\"entry\":\"E1\"}")), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, declared.Status);
        Assert.Equal("{\"queueDeclared\":true,\"queueItemResult\":{\"entry\":\"E1\"}}", declared.OutputPayloadJson);

        var resolved = await executor.ExecuteAsync(Ctx(("Result", "{\"entry\":\"{{nodes.erp.output.n}}\"}"), ("ResultResolved", "{\"entry\":\"E2\"}")), CancellationToken.None);
        Assert.Equal("{\"queueDeclared\":true,\"queueItemResult\":{\"entry\":\"E2\"}}", resolved.OutputPayloadJson);

        var none = await executor.ExecuteAsync(Ctx(), CancellationToken.None);
        Assert.Equal("{\"result\":{\"agent\":true}}", none.OutputPayloadJson);

        // Owner decision 2026-11-28: the result is produced for a Failed end too (the run-failure logic is unchanged: the node still reports Failed with no error category).
        var failedOutcome = await executor.ExecuteAsync(Ctx(("Outcome", "Failed"), ("Result", "{\"entry\":\"E1\"}")), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Failed, failedOutcome.Status);
        Assert.Null(failedOutcome.ErrorCategory);
        // Owner fix B (2026-11-28): a Failed end always declares its failure (default reason BUSINESS_FAILED).
        Assert.Equal("{\"queueDeclared\":true,\"queueItemResult\":{\"entry\":\"E1\"},\"queueFailure\":{\"reasonCode\":\"BUSINESS_FAILED\"}}", failedOutcome.OutputPayloadJson);

        var failedPlain = await executor.ExecuteAsync(Ctx(("Outcome", "Failed")), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Failed, failedPlain.Status);
        Assert.Equal("{\"queueDeclared\":true,\"queueFailure\":{\"reasonCode\":\"BUSINESS_FAILED\"}}", failedPlain.OutputPayloadJson);

        foreach (var bad in new[] { "[1]", "5", "not json", "{\"a\":\"{{input.x}}\"}" })
        {
            var refused = await executor.ExecuteAsync(Ctx(("Result", bad)), CancellationToken.None);
            Assert.Equal(NodeExecutionStatus.Failed, refused.Status);
            Assert.Equal(NodeErrorCategory.Validation, refused.ErrorCategory);
        }
    }

    // ---------------------------------------------------------------- bindings

    /// <summary>QueueId is not bindable on either step, Content and Result are JSON mappings resolved beside the authored text, Reference and BatchId resolve as text, and a binding in QueueId stays literal.</summary>
    [Fact]
    public void Bindings_QueueIdIsNeverBindable_AndMappingsResolveBesideTheAuthoredText()
    {
        Assert.DoesNotContain("QueueId", NodeBindings.BindableKeys("queue.add_item"));
        Assert.DoesNotContain("QueueId", NodeBindings.BindableKeys("queue.read_items"));
        Assert.Equal(new[] { "BatchId", "Content", "Reference", "ReportingFields", "Rows" }, NodeBindings.BindableKeys("queue.add_item").OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(new[] { "BatchId", "CreatedFrom", "CreatedTo" }, NodeBindings.BindableKeys("queue.read_items").OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(new[] { "ErrorMessage", "ReportingFields", "Result" }, NodeBindings.BindableKeys("terminal").OrderBy(k => k, StringComparer.Ordinal));
        Assert.True(NodeBindings.IsMappingProperty("queue.add_item", "Content"));
        Assert.True(NodeBindings.IsMappingProperty("terminal", "Result"));

        var scope = new BindingScope(null, new Dictionary<string, RetainedOutput>(), new Dictionary<string, AssetBindingValue>(), new LoopFrame("{\"Invoice\":\"INV-7\",\"Amount\":12.5}", 0, 1));
        var properties = new Dictionary<string, string>
        {
            ["QueueId"] = "{{input.queue}}",
            ["Content"] = "{\"invoice\":\"{{item.Invoice}}\",\"amount\":\"{{item.Amount}}\"}",
            ["Reference"] = "{{item.Invoice}}",
        };
        Assert.True(NodeBindings.TryResolveForNode("queue.add_item", properties, scope, out var resolved, out _, out var error), error);
        Assert.Equal("{{input.queue}}", resolved["QueueId"]);
        Assert.Equal("INV-7", resolved["Reference"]);
        using var content = JsonDocument.Parse(resolved["ContentResolved"]);
        Assert.Equal("INV-7", content.RootElement.GetProperty("invoice").GetString());
        Assert.Equal(12.5, content.RootElement.GetProperty("amount").GetDouble());
        Assert.Contains("{{item.Invoice}}", resolved["Content"], StringComparison.Ordinal);

        // A value that looks like a binding or a formula inside a row value arrives byte-identical as data (a single pass, never re-scanned).
        var hostileScope = new BindingScope(null, new Dictionary<string, RetainedOutput>(), new Dictionary<string, AssetBindingValue>(), new LoopFrame("{\"Invoice\":\"{{secret}}=HYPERLINK(\\\"x\\\")\",\"Amount\":1}", 0, 1));
        Assert.True(NodeBindings.TryResolveForNode("queue.add_item", properties, hostileScope, out var hostileResolved, out _, out error), error);
        using var hostileContent = JsonDocument.Parse(hostileResolved["ContentResolved"]);
        Assert.Equal("{{secret}}=HYPERLINK(\"x\")", hostileContent.RootElement.GetProperty("invoice").GetString());
    }
}
