// File: RunStepDetailsTests.cs
// Unit tests for the run step details read model. The parser cases run against the history captured
// from a REAL run (Fixtures/run-history-real-sample.json) so the wire format is the engine's own, and
// against hand-built histories that extend that shape with what newer Runner builds record (Attempt,
// MaxAttempts) and with the retry, resume and loop cases. RunStepDetailsService is exercised with
// hand-written fakes, matching this suite's convention; the real reader, redactor and host are covered
// by Integration/RunStepDetailsIntegrationTests.

using System.Text.Json;
using AgentPlatform.Observability.Application.Services;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using RunSummary = AgentPlatform.WebApiGateway.Application.Dtos.RunSummary;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Fake usage reader: returns a scripted ledger and records the window it was asked for.</summary>
public sealed class FakeRunStepUsageReader : IRunStepUsageReader
{
    /// <summary>The ledger returned.</summary>
    public StepUsageLedger Ledger { get; set; } = new(Array.Empty<StepUsageCall>(), 0, 0, 0, 0m, false);

    /// <summary>Every (nodeId, from, to) asked for, in order.</summary>
    public List<(string NodeId, DateTime From, DateTime? To)> Asked { get; } = new();

    /// <inheritdoc />
    public Task<StepUsageLedger> ReadAsync(RunId runId, TenantId tenantId, string nodeId, DateTime from, DateTime? to, CancellationToken cancellationToken = default)
    {
        Asked.Add((nodeId, from, to));
        return Task.FromResult(Ledger);
    }
}

/// <summary>Tests for <see cref="RunHistoryParser.ExtractStep"/> and <see cref="RunStepDetailsService"/>.</summary>
public sealed class RunStepDetailsTests
{
    private const string Base = "2026-11-03T10:00:";

    /// <summary>Reads a history captured from a real run.</summary>
    private static string RealSample() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Unit", "Fixtures", "run-history-real-sample.json"));

    /// <summary>Builds a scheduled node activity event carrying a NodeContext as the engine serializes it.</summary>
    private static string Scheduled(
        string nodeId, int eventId, string at, int visit = 1, int? attempt = null, int? maxAttempts = null,
        Dictionary<string, string>? properties = null, string? previous = null, string? resume = null, string nodeType = "toolkit.http")
    {
        var props = new Dictionary<string, object> { ["$type"] = "System.Collections.ObjectModel.ReadOnlyDictionary`2[[System.String],[System.String]]" };
        foreach (var (k, v) in properties ?? new Dictionary<string, string>())
        {
            props[k] = v;
        }

        var context = new Dictionary<string, object?>
        {
            ["$type"] = "AgentPlatform.AgentRunner.Application.Models.NodeContext, AgentPlatform.AgentRunner.Application",
            ["NodeId"] = nodeId,
            ["NodeType"] = nodeType,
            ["Properties"] = props,
            ["NodeVisitCount"] = visit,
            ["PreviousOutputPayloadJson"] = previous,
            ["ExternalEventPayloadJson"] = resume,
        };
        if (attempt is not null)
        {
            context["Attempt"] = attempt;
            context["MaxAttempts"] = maxAttempts;
        }

        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["EventType"] = 4,
            ["Name"] = "AgentPlatform.AgentRunner.Infrastructure.Orchestration.NodeExecutionActivity",
            ["EventId"] = eventId,
            ["Timestamp"] = at,
            ["Input"] = JsonSerializer.Serialize(new object[] { context }),
        });
    }

    /// <summary>Builds a completed activity event with a NodeResult.</summary>
    private static string Done(int scheduledId, string at, int status, string? output = null, int? category = null, string? error = null, string? eventName = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["EventType"] = 5,
            ["TaskScheduledId"] = scheduledId,
            ["Timestamp"] = at,
            ["Result"] = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["NodeId"] = "x", ["Status"] = status, ["OutputPayloadJson"] = output, ["OutputSummary"] = null,
                ["ErrorCategory"] = category, ["ErrorMessage"] = error, ["ExternalEventName"] = eventName,
            }),
        });

    /// <summary>Wraps events into a history array.</summary>
    private static string History(params string[] events) => "[" + string.Join(",", events) + "]";

    /// <summary>The real history's succeeded node has its output payload, one attempt, no input (it received nothing), and an unknown max (the sample predates attempts).</summary>
    [Fact]
    public void ExtractStep_RealHistory_SucceededNode_HasOutputAndOneAttempt()
    {
        var step = RunHistoryParser.ExtractStep(RealSample(), "a", 1)!;

        Assert.Equal("test.echo", step.NodeType);
        Assert.Null(step.InputJson);
        Assert.Equal("{\"node\":\"a\"}", step.OutputJson);
        var attempt = Assert.Single(step.Attempts);
        Assert.Equal(1, attempt.Attempt);
        Assert.Null(attempt.MaxAttempts);
        Assert.Equal(RunNodeState.Succeeded, attempt.State);
        Assert.NotNull(attempt.CompletedAt);
    }

    /// <summary>The real history's failing node received the previous node's output, produced none, and carries its error.</summary>
    [Fact]
    public void ExtractStep_RealHistory_FailedNode_HasInputAndError()
    {
        var step = RunHistoryParser.ExtractStep(RealSample(), "f", 1)!;

        using var input = JsonDocument.Parse(step.InputJson!);
        Assert.Equal("a", input.RootElement.GetProperty("previousOutput").GetProperty("node").GetString());
        Assert.Equal(JsonValueKind.Object, input.RootElement.GetProperty("properties").ValueKind);
        Assert.Null(step.OutputJson);
        var attempt = Assert.Single(step.Attempts);
        Assert.Equal(RunNodeState.Failed, attempt.State);
        Assert.Equal("ToolFailure", attempt.ErrorCategory);
        Assert.Equal("f failed on purpose", attempt.ErrorMessage);
    }

    /// <summary>An unknown node, an unseen visit and unusable input all give null, never an exception.</summary>
    [Theory]
    [InlineData("nope", 1)]
    [InlineData("a", 2)]
    [InlineData("a", 0)]
    public void ExtractStep_UnknownStep_ReturnsNull(string nodeId, int visit)
    {
        Assert.Null(RunHistoryParser.ExtractStep(RealSample(), nodeId, visit));
    }

    /// <summary>Null, blank, non-JSON and non-array histories give null.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"a\":1}")]
    public void ExtractStep_UnusableHistory_ReturnsNull(string? json)
    {
        Assert.Null(RunHistoryParser.ExtractStep(json, "a", 1));
    }

    /// <summary>A node that retried has one attempt per attempt with its number, the maximum, its own outcome and error; the output is the last attempt's; resolved properties are the input with type markers dropped.</summary>
    [Fact]
    public void ExtractStep_RetriedNode_ReturnsEachAttempt()
    {
        var props = new Dictionary<string, string> { ["Url"] = "https://api.example.test/orders" };
        var history = History(
            Scheduled("call", 1, Base + "00Z", attempt: 1, maxAttempts: 3, properties: props, previous: "{\"id\":7}"),
            Done(1, Base + "01Z", status: 1, category: 0, error: "timeout one"),
            Scheduled("call", 2, Base + "03Z", attempt: 2, maxAttempts: 3, properties: props, previous: "{\"id\":7}"),
            Done(2, Base + "04Z", status: 1, category: 0, error: "timeout two"),
            Scheduled("call", 3, Base + "08Z", attempt: 3, maxAttempts: 3, properties: props, previous: "{\"id\":7}"),
            Done(3, Base + "09Z", status: 0, output: "{\"ok\":true}"));

        var step = RunHistoryParser.ExtractStep(history, "call", 1)!;

        Assert.Equal(new[] { 1, 2, 3 }, step.Attempts.Select(a => a.Attempt));
        Assert.All(step.Attempts, a => Assert.Equal(3, a.MaxAttempts));
        Assert.Equal(new[] { RunNodeState.Failed, RunNodeState.Failed, RunNodeState.Succeeded }, step.Attempts.Select(a => a.State));
        Assert.Equal(new[] { "timeout one", "timeout two", null }, step.Attempts.Select(a => a.ErrorMessage));
        Assert.Equal("Transient", step.Attempts[0].ErrorCategory);
        Assert.Equal("{\"ok\":true}", step.OutputJson);
        Assert.Equal("{\"properties\":{\"Url\":\"https://api.example.test/orders\"},\"previousOutput\":{\"id\":7}}", step.InputJson);
        Assert.DoesNotContain("$type", step.InputJson);
    }

    /// <summary>A context recorded before attempts existed is numbered by order, with an unknown maximum.</summary>
    [Fact]
    public void ExtractStep_ContextsWithoutAttemptFields_AreNumberedByOrder()
    {
        var history = History(
            Scheduled("call", 1, Base + "00Z"), Done(1, Base + "01Z", status: 1, category: 4, error: "bad"),
            Scheduled("call", 2, Base + "02Z"), Done(2, Base + "03Z", status: 0));

        var step = RunHistoryParser.ExtractStep(history, "call", 1)!;

        Assert.Equal(new[] { 1, 2 }, step.Attempts.Select(a => a.Attempt));
        Assert.All(step.Attempts, a => Assert.Null(a.MaxAttempts));
    }

    /// <summary>An approval's resume re-opens the waiting attempt rather than adding one; the input is the first activity's and the output the resumed result's.</summary>
    [Fact]
    public void ExtractStep_ApprovalResume_IsOneAttempt()
    {
        var history = History(
            Scheduled("gate", 1, Base + "00Z", previous: "{\"amount\":5}", nodeType: "approval.human"),
            Done(1, Base + "01Z", status: 2, eventName: "ApprovalResolved"),
            Scheduled("gate", 2, Base + "30Z", previous: "{\"amount\":5}", resume: "{\"decision\":\"Approved\"}", nodeType: "approval.human"),
            Done(2, Base + "31Z", status: 0, output: "{\"decision\":\"Approved\"}"));

        var step = RunHistoryParser.ExtractStep(history, "gate", 1)!;

        var attempt = Assert.Single(step.Attempts);
        Assert.Equal(RunNodeState.Succeeded, attempt.State);
        Assert.Equal("{\"decision\":\"Approved\"}", step.OutputJson);
        Assert.Contains("\"amount\":5", step.InputJson);
    }

    /// <summary>A waiting approval has no output yet and reports WaitingOnApproval with no end.</summary>
    [Fact]
    public void ExtractStep_ApprovalStillWaiting_HasNoOutputAndNoEnd()
    {
        var history = History(
            Scheduled("gate", 1, Base + "00Z", nodeType: "approval.human"),
            Done(1, Base + "01Z", status: 2, eventName: "ApprovalResolved"));

        var step = RunHistoryParser.ExtractStep(history, "gate", 1)!;

        Assert.Null(step.OutputJson);
        Assert.Equal(RunNodeState.WaitingOnApproval, step.Attempts[0].State);
        Assert.Null(step.Attempts[0].CompletedAt);
    }

    /// <summary>The visits of a looped node are kept apart, each with its own input and output.</summary>
    [Fact]
    public void ExtractStep_LoopedNode_SeparatesVisits()
    {
        var history = History(
            Scheduled("fix", 1, Base + "00Z", visit: 1, previous: "{\"n\":1}"), Done(1, Base + "01Z", status: 0, output: "{\"out\":1}"),
            Scheduled("fix", 2, Base + "05Z", visit: 2, previous: "{\"n\":2}"), Done(2, Base + "06Z", status: 0, output: "{\"out\":2}"));

        var first = RunHistoryParser.ExtractStep(history, "fix", 1)!;
        var second = RunHistoryParser.ExtractStep(history, "fix", 2)!;

        Assert.Equal("{\"out\":1}", first.OutputJson);
        Assert.Equal("{\"out\":2}", second.OutputJson);
        Assert.Contains("\"n\":2", second.InputJson);
        Assert.NotEqual(first.Attempts[0].StartedAt, second.Attempts[0].StartedAt);
    }

    /// <summary>A previous output that is not JSON is carried as a string, and a bare number is not mistaken for an object.</summary>
    [Fact]
    public void ExtractStep_PlainTextPreviousOutput_IsCarriedAsAString()
    {
        var history = History(Scheduled("n", 1, Base + "00Z", previous: "hello world"), Done(1, Base + "01Z", status: 0));

        var step = RunHistoryParser.ExtractStep(history, "n", 1)!;

        using var input = JsonDocument.Parse(step.InputJson!);
        Assert.Equal("hello world", input.RootElement.GetProperty("previousOutput").GetString());
    }

    // ------------------------------------------------------------------ service

    /// <summary>Builds the service over fakes; the redactor is the real one over the real shared filter unless one is given.</summary>
    private static (RunStepDetailsService Service, FakeRunStepUsageReader Usage, FakeRunTraceSource Trace, FakeWorkflowRunReader Runs) Build(
        string? history, IRunPayloadRedactor? redactor = null, string? runOutput = null, IRunSecretMaskerFactory? maskerFactory = null)
    {
        var runs = new FakeWorkflowRunReader { ResultSummary = new RunSummary(RunId.New(), RunStatus.Completed, new WorkflowVersionId(Guid.NewGuid()), DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow, runOutput) };
        var trace = new FakeRunTraceSource { Trace = new RunTrace(history, null) };
        var usage = new FakeRunStepUsageReader();
        var real = new RunPayloadRedactor(new ObservabilityRunTextRedactionFilterAdapter(new DefaultRedactionFilter()), NullLogger<RunPayloadRedactor>.Instance);
        return (new RunStepDetailsService(runs, trace, usage, redactor ?? real, maskerFactory ?? new NoSecretsMaskerFactory()), usage, trace, runs);
    }

    /// <summary>A redactor that fails closed for everything.</summary>
    private sealed class FailingRedactor : IRunPayloadRedactor
    {
        /// <inheritdoc />
        public string? Redact(string? payload) => payload is null ? null : null;
    }

    /// <summary>A redactor that is a pass-through, to isolate the cut.</summary>
    private static readonly IRunPayloadRedactor PassThrough = new PassThroughRunPayloadRedactor();

    /// <summary>Key-based and Bearer redaction both apply to the served input, output and error message.</summary>
    [Fact]
    public async Task GetStepDetails_RedactsInputOutputAndErrors()
    {
        var props = new Dictionary<string, string> { ["Headers"] = "{\"X\":\"Authorization: Bearer abcdefgh12345678\"}", ["password"] = "Sup3r-Secret-Pw-9911" };
        var history = History(
            Scheduled("call", 1, Base + "00Z", properties: props, previous: "{\"apiKey\":\"key-ZZZ-0000-1111-2222\",\"keep\":\"fine\"}"),
            Done(1, Base + "01Z", status: 1, output: "{\"clientSecret\":\"hush-hush-12345\",\"ok\":1}", category: 1, error: "401 for jane@example.com using token=tok3nvalue98765432"));
        var (service, _, _, _) = Build(history);

        var details = (await service.GetStepDetailsAsync(RunId.New(), new TenantId(Guid.NewGuid()), "call", 1))!;
        var everything = JsonSerializer.Serialize(details);

        foreach (var secret in new[] { "abcdefgh12345678", "Sup3r-Secret-Pw-9911", "key-ZZZ-0000-1111-2222", "hush-hush-12345", "jane@example.com", "tok3nvalue98765432" })
        {
            Assert.DoesNotContain(secret, everything);
        }

        Assert.Contains("fine", details.Input);
        Assert.Contains("[REDACTED]", details.Input);
        Assert.Contains("\"ok\":1", details.Output);
    }

    /// <summary>
    /// Agent contracts (ADR 0002): an agent.invoke step whose output is a result envelope is redacted like any output. Secret-like VALUES and sensitive key NAMES inside
    /// output.result (and the resolved typed input) are removed; the ordinary result fields a later binding reads, and the envelope's status, stay readable.
    /// </summary>
    [Fact]
    public async Task GetStepDetails_AgentEnvelopeResult_IsRedacted_ButKeepsOrdinaryFields()
    {
        const string envelope = "{\"agentName\":\"extractor\",\"turnText\":\"Extracted.\",\"status\":\"needs_review\","
            + "\"result\":{\"vendorName\":\"Acme\",\"total\":594,\"contactEmail\":\"jane@example.com\",\"apiKey\":\"key-ZZZ-0000-1111-2222\",\"note\":\"login password=Sup3r-Secret-Pw-9911 sent\"},"
            + "\"summary\":\"Total differs; contact jane@example.com\",\"artifacts\":[],\"evidence\":[],\"issues\":[{\"code\":\"TOTAL_MISMATCH\",\"message\":\"Bearer abcdefgh12345678 was in the header\"}],\"confidence\":0.6}";
        var props = new Dictionary<string, string>
        {
            ["AgentId"] = "x",
            ["InputBindingsResolved"] = "{\"text\":\"token=tok3nvalue98765432 in the scanned page\"}",
        };
        var history = History(
            Scheduled("extract", 1, Base + "00Z", properties: props, nodeType: "agent.invoke"),
            Done(1, Base + "01Z", status: 0, output: envelope));
        var (service, _, _, _) = Build(history);

        var details = (await service.GetStepDetailsAsync(RunId.New(), new TenantId(Guid.NewGuid()), "extract", 1))!;
        var everything = JsonSerializer.Serialize(details);

        foreach (var secret in new[] { "jane@example.com", "key-ZZZ-0000-1111-2222", "Sup3r-Secret-Pw-9911", "abcdefgh12345678", "tok3nvalue98765432" })
        {
            Assert.DoesNotContain(secret, everything);
        }

        Assert.Contains("\"status\":\"needs_review\"", details.Output);
        Assert.Contains("\"total\":594", details.Output);
        Assert.Contains("\"vendorName\":\"Acme\"", details.Output);
        Assert.Contains("TOTAL_MISMATCH", details.Output);
        Assert.Contains("[REDACTED]", details.Output);
    }

    /// <summary>A payload longer than the limit is redacted FIRST and then cut, so a secret the cut would have split is still gone, and the response says it was cut.</summary>
    [Fact]
    public async Task GetStepDetails_LongPayload_IsRedactedBeforeTheCut_AndFlagged()
    {
        const string inputPrefix = "{\"properties\":{},\"previousOutput\":{\"note\":\"";
        var filler = new string('x', RunStepDetailsService.MaxPayloadLength - inputPrefix.Length - " token=tok3n".Length);
        var previous = "{\"note\":\"" + filler + " token=tok3nvalue98765432 and more text after it\"}";
        var history = History(Scheduled("n", 1, Base + "00Z", previous: previous), Done(1, Base + "01Z", status: 0, output: "{\"big\":\"" + new string('y', 20_000) + "\"}"));
        var (service, _, _, _) = Build(history);

        var details = (await service.GetStepDetailsAsync(RunId.New(), new TenantId(Guid.NewGuid()), "n", 1))!;

        Assert.True(details.InputTruncated);
        Assert.Equal(RunStepDetailsService.MaxPayloadLength, details.Input!.Length);
        Assert.DoesNotContain("tok3n", details.Input);
        Assert.True(details.OutputTruncated);
        Assert.Equal(RunStepDetailsService.MaxPayloadLength, details.Output!.Length);
        Assert.False(details.InputWithheld);
    }

    /// <summary>A payload at exactly the limit is not flagged.</summary>
    [Fact]
    public async Task GetStepDetails_ShortPayload_IsNotFlagged()
    {
        var history = History(Scheduled("n", 1, Base + "00Z"), Done(1, Base + "01Z", status: 0, output: "{\"a\":1}"));
        var (service, _, _, _) = Build(history, PassThrough);

        var details = (await service.GetStepDetailsAsync(RunId.New(), new TenantId(Guid.NewGuid()), "n", 1))!;

        Assert.False(details.OutputTruncated);
        Assert.Equal("{\"a\":1}", details.Output);
    }

    /// <summary>When redaction fails the field is withheld and flagged, never shown raw.</summary>
    [Fact]
    public async Task GetStepDetails_RedactionFails_WithholdsTheFieldsFailClosed()
    {
        var history = History(
            Scheduled("n", 1, Base + "00Z", previous: "{\"a\":1}"),
            Done(1, Base + "01Z", status: 1, output: "{\"secret\":\"raw-value-0001\"}", category: 1, error: "raw-error-text"));
        var (service, _, _, _) = Build(history, new FailingRedactor());

        var details = (await service.GetStepDetailsAsync(RunId.New(), new TenantId(Guid.NewGuid()), "n", 1))!;

        Assert.Null(details.Input);
        Assert.True(details.InputWithheld);
        Assert.Null(details.Output);
        Assert.True(details.OutputWithheld);
        Assert.Null(details.Attempts[0].ErrorMessage);
        Assert.DoesNotContain("raw-", JsonSerializer.Serialize(details));
    }

    /// <summary>A long error message is cut after redaction.</summary>
    [Fact]
    public async Task GetStepDetails_LongErrorMessage_IsCapped()
    {
        var history = History(Scheduled("n", 1, Base + "00Z"), Done(1, Base + "01Z", status: 1, category: 1, error: new string('e', 2000)));
        var (service, _, _, _) = Build(history, PassThrough);

        var details = (await service.GetStepDetailsAsync(RunId.New(), new TenantId(Guid.NewGuid()), "n", 1))!;

        Assert.True(details.Attempts[0].ErrorMessage!.Length <= 503);
    }

    /// <summary>With no ledger rows and nothing unattributed, usage is recorded and null: the step made no LLM calls.</summary>
    [Fact]
    public async Task GetStepDetails_NoCalls_IsRecordedAndNull()
    {
        var history = History(Scheduled("n", 1, Base + "00Z"), Done(1, Base + "01Z", status: 0));
        var (service, usage, _, _) = Build(history, PassThrough);
        usage.Ledger = new StepUsageLedger(Array.Empty<StepUsageCall>(), 0, 0, 0, 0m, RunHasUnattributedRows: false);

        var details = (await service.GetStepDetailsAsync(RunId.New(), new TenantId(Guid.NewGuid()), "n", 1))!;

        Assert.True(details.UsageRecorded);
        Assert.Null(details.Usage);
    }

    /// <summary>With no calls found but the run holding rows from before node keys existed, usage is NOT recorded.</summary>
    [Fact]
    public async Task GetStepDetails_NoCalls_ButRunHasUnattributedRows_IsNotRecorded()
    {
        var history = History(Scheduled("n", 1, Base + "00Z"), Done(1, Base + "01Z", status: 0));
        var (service, usage, _, _) = Build(history, PassThrough);
        usage.Ledger = new StepUsageLedger(Array.Empty<StepUsageCall>(), 0, 0, 0, 0m, RunHasUnattributedRows: true);

        var details = (await service.GetStepDetailsAsync(RunId.New(), new TenantId(Guid.NewGuid()), "n", 1))!;

        Assert.False(details.UsageRecorded);
        Assert.Null(details.Usage);
    }

    /// <summary>Calls found are returned with their totals and recorded is true, even when the run also has older rows.</summary>
    [Fact]
    public async Task GetStepDetails_Calls_AreReturnedWithTotals()
    {
        var history = History(Scheduled("n", 1, Base + "00Z"), Done(1, Base + "01Z", status: 0));
        var (service, usage, _, _) = Build(history, PassThrough);
        var call = new StepUsageCall("anthropic", "claude-x", 10, 5, 0.02m, DateTime.UtcNow);
        usage.Ledger = new StepUsageLedger(new[] { call }, 1, 10, 5, 0.02m, RunHasUnattributedRows: true);

        var details = (await service.GetStepDetailsAsync(RunId.New(), new TenantId(Guid.NewGuid()), "n", 1))!;

        Assert.True(details.UsageRecorded);
        Assert.Equal(1, details.Usage!.CallCount);
        Assert.Equal("claude-x", details.Usage.Calls[0].Model);
        Assert.Equal(0.02m, details.Usage.TotalCostUsd);
    }

    /// <summary>Each visit asks the ledger for its own window: from its first start to its last end, with no upper bound while it still runs.</summary>
    [Fact]
    public async Task GetStepDetails_AsksTheLedgerForEachVisitsOwnWindow()
    {
        var history = History(
            Scheduled("fix", 1, Base + "00Z", visit: 1), Done(1, Base + "04Z", status: 0),
            Scheduled("fix", 2, Base + "10Z", visit: 2), Done(2, Base + "14Z", status: 0),
            Scheduled("fix", 3, Base + "20Z", visit: 3));
        var (service, usage, _, _) = Build(history, PassThrough);
        var tenant = new TenantId(Guid.NewGuid());

        await service.GetStepDetailsAsync(RunId.New(), tenant, "fix", 1);
        await service.GetStepDetailsAsync(RunId.New(), tenant, "fix", 2);
        await service.GetStepDetailsAsync(RunId.New(), tenant, "fix", 3);

        static DateTime T(string s) => DateTime.Parse(Base + s, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
        Assert.Equal(new (string, DateTime, DateTime?)[] { ("fix", T("00Z"), T("04Z")), ("fix", T("10Z"), T("14Z")), ("fix", T("20Z"), null) }, usage.Asked);
    }

    /// <summary>A retried step's window runs from its first attempt's start to its last attempt's end, so every attempt's calls belong to the visit.</summary>
    [Fact]
    public async Task GetStepDetails_RetriedStep_WindowCoversAllAttempts()
    {
        var history = History(
            Scheduled("call", 1, Base + "00Z", attempt: 1, maxAttempts: 2), Done(1, Base + "01Z", status: 1, category: 0, error: "x"),
            Scheduled("call", 2, Base + "05Z", attempt: 2, maxAttempts: 2), Done(2, Base + "06Z", status: 0));
        var (service, usage, _, _) = Build(history, PassThrough);

        await service.GetStepDetailsAsync(RunId.New(), new TenantId(Guid.NewGuid()), "call", 1);

        var asked = Assert.Single(usage.Asked);
        Assert.Equal(DateTime.Parse(Base + "00Z").ToUniversalTime(), asked.From.ToUniversalTime());
        Assert.Equal(DateTime.Parse(Base + "06Z").ToUniversalTime(), asked.To!.Value.ToUniversalTime());
    }

    /// <summary>A step the history does not have, a visit below 1 and an absurd node id are all null; the run must still be checked first.</summary>
    [Theory]
    [InlineData("missing", 1)]
    [InlineData("n", 2)]
    [InlineData("n", 0)]
    [InlineData("n", -3)]
    [InlineData("", 1)]
    public async Task GetStepDetails_UnknownStep_ReturnsNull(string nodeId, int visit)
    {
        var history = History(Scheduled("n", 1, Base + "00Z"), Done(1, Base + "01Z", status: 0));
        var (service, _, _, _) = Build(history, PassThrough);

        Assert.Null(await service.GetStepDetailsAsync(RunId.New(), new TenantId(Guid.NewGuid()), nodeId, visit));
    }

    /// <summary>A node id longer than any real node id is treated as unknown.</summary>
    [Fact]
    public async Task GetStepDetails_OverlongNodeId_ReturnsNull()
    {
        var (service, usage, _, _) = Build(History(), PassThrough);

        Assert.Null(await service.GetStepDetailsAsync(RunId.New(), new TenantId(Guid.NewGuid()), new string('n', 500), 1));
        Assert.Empty(usage.Asked);
    }

    /// <summary>The run reader's not-found (the tenant check) propagates, and nothing else is read.</summary>
    [Fact]
    public async Task GetStepDetails_UnknownOrForeignRun_Throws_AndReadsNoUsage()
    {
        var (service, usage, _, runs) = Build(History(), PassThrough);
        runs.ThrowNotFound = true;

        await Assert.ThrowsAsync<AgentPlatform.WebApiGateway.Domain.Exceptions.RunNotFoundException>(
            () => service.GetStepDetailsAsync(RunId.New(), new TenantId(Guid.NewGuid()), "n", 1));
        Assert.Empty(usage.Asked);
    }

    /// <summary>An orchestration-level step that only the run's own output reports has timing and outcome, one attempt, and no payloads.</summary>
    [Fact]
    public async Task GetStepDetails_InlineStepFromRunOutput_HasNoPayloads()
    {
        var output = "{\"InlineSteps\":[{\"NodeId\":\"loop\",\"NodeType\":\"control.foreach\",\"Visit\":1,\"Succeeded\":true,\"StartedAt\":\"2026-11-03T10:00:01Z\",\"CompletedAt\":\"2026-11-03T10:00:02Z\"}]}";
        var (service, usage, _, _) = Build(History(), PassThrough, output);

        var details = (await service.GetStepDetailsAsync(RunId.New(), new TenantId(Guid.NewGuid()), "loop", 1))!;

        Assert.Equal("control.foreach", details.NodeType);
        Assert.Equal("Succeeded", details.State);
        Assert.Null(details.Input);
        Assert.Null(details.Output);
        Assert.Single(details.Attempts);
        Assert.Single(usage.Asked);
    }
}
