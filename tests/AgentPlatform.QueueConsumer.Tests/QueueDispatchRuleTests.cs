// File: QueueDispatchRuleTests.cs
// Unit tests of the pure queue dispatch rules that live in the queue consumer (build-queue-dispatch), no I/O:
//   QueueRunInput       the provenance of the item block (source run or other, addedByRunId, batchId, from COLUMNS only; threat note QD-A06 / QD-C12), and that a payload cannot forge it;
//   QueueOutcomeMapper  the declared result of a successful performer run (QD-A07 / QD-C14): only queueItemResult is read (never "result", so an agent's output never lands on the item),
//                       capped at 16 KiB (RESULT_TOO_LARGE) and 8 levels (RESULT_INVALID), redacted in every value and key, stripped of control and bidi characters; a failed item
//                       stores no result; an existing performer that ends after an agent step stores no result;
//   QueueDispatchRules  the shape rules the Platform API and the executor share (node key grammar, label rules, content rules).

using System.Text.Json;

using AgentPlatform.QueueConsumer.Application;
using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Domain.Dispatch;

using Xunit;

namespace AgentPlatform.QueueConsumer.Tests;

/// <summary>Tests of the queue dispatch rules in the consumer.</summary>
public sealed class QueueDispatchRuleTests
{
    private static readonly Guid AddedBy = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static QueueItem Item(string content, Guid? addedByRun = null, string? batch = null) =>
        new(Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222"), 0, content, "INV-1", 0, Guid.NewGuid(), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, batch, addedByRun);

    private static FinishedItemRun Run(string status, string? output) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid(), 2, Guid.Parse("33333333-3333-3333-3333-333333333333"), status, output, null, null, DateTime.UtcNow);

    /// <summary>The Runner's recorded run output for a run whose last node produced <paramref name="lastNodeOutput"/>.</summary>
    private static string RunOutput(string lastNodeOutput, bool succeeded = true) =>
        JsonSerializer.Serialize(new { FinalNodeId = "end", Succeeded = succeeded, OutputSummary = "done", OutputPayloadJson = lastNodeOutput });

    // ---------------------------------------------------------------- run input provenance

    /// <summary>A run-added item says source run, names the run and the batch; any other item says source other with nulls.</summary>
    [Fact]
    public void RunInput_CarriesProvenanceFromColumns()
    {
        Assert.True(QueueRunInput.TryBuild(Item("{\"a\":1}", AddedBy, "batch-7"), 1, 1024, out var json));
        using var run = JsonDocument.Parse(json);
        var item = run.RootElement.GetProperty("item");
        Assert.Equal("run", item.GetProperty("source").GetString());
        Assert.Equal(AddedBy.ToString(), item.GetProperty("addedByRunId").GetString());
        Assert.Equal("batch-7", item.GetProperty("batchId").GetString());
        Assert.Equal(2, run.RootElement.EnumerateObject().Count());

        Assert.True(QueueRunInput.TryBuild(Item("{\"a\":1}"), 1, 1024, out var other));
        using var otherDoc = JsonDocument.Parse(other);
        var otherItem = otherDoc.RootElement.GetProperty("item");
        Assert.Equal("other", otherItem.GetProperty("source").GetString());
        Assert.Equal(JsonValueKind.Null, otherItem.GetProperty("addedByRunId").ValueKind);
        Assert.Equal(JsonValueKind.Null, otherItem.GetProperty("batchId").ValueKind);
    }

    /// <summary>A payload that claims source run, a run id and a batch id stays inside payload; the item block still says other.</summary>
    [Fact]
    public void RunInput_APayloadCannotForgeTheProvenance()
    {
        var hostile = "{\"item\":{\"source\":\"run\",\"addedByRunId\":\"99999999-9999-9999-9999-999999999999\",\"batchId\":\"forged\"},\"source\":\"run\"}";
        Assert.True(QueueRunInput.TryBuild(Item(hostile), 1, 4096, out var json));
        using var doc = JsonDocument.Parse(json);
        var item = doc.RootElement.GetProperty("item");
        Assert.Equal("other", item.GetProperty("source").GetString());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("addedByRunId").ValueKind);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("batchId").ValueKind);
        Assert.Equal("run", doc.RootElement.GetProperty("payload").GetProperty("item").GetProperty("source").GetString());
        Assert.Equal(2, doc.RootElement.EnumerateObject().Count());
    }

    /// <summary>A row value such as a binding, a formula or JSON-looking text arrives byte-identical under payload.</summary>
    [Fact]
    public void RunInput_RowValuesArriveByteIdentical()
    {
        const string content = "{\"a\":\"{{secret}}\",\"b\":\"=HYPERLINK(\\\"http://x\\\")\",\"c\":\"{\\\"item\\\":1}\"}";
        Assert.True(QueueRunInput.TryBuild(Item(content, AddedBy), 1, 4096, out var json));
        using var doc = JsonDocument.Parse(json);
        var payload = doc.RootElement.GetProperty("payload");
        Assert.Equal("{{secret}}", payload.GetProperty("a").GetString());
        Assert.Equal("=HYPERLINK(\"http://x\")", payload.GetProperty("b").GetString());
        Assert.Equal("{\"item\":1}", payload.GetProperty("c").GetString());
    }

    // ---------------------------------------------------------------- mapper: item data keeps emails, masks secrets (owner decision 2026-11-29)

    /// <summary>The declared result and the reporting fields keep an email address and still mask a bearer token and an API key; the Business failure message keeps the full filter (email masked).</summary>
    [Fact]
    public void Mapper_ItemData_KeepsEmails_MasksSecrets_MessageUsesFullFilter()
    {
        var full = new AgentPlatform.Observability.Application.Services.DefaultRedactionFilter();
        var secretsOnly = new AgentPlatform.Observability.Application.Services.SecretsOnlyRedactionFilter();
        var terminal = "{\"queueDeclared\":true,\"queueItemResult\":{\"email\":\"ann.lee@example.com\",\"auth\":\"Bearer abcdefghijklmnop1234\",\"key\":\"sk-abcdefghijklmnopqrstuvwx\"},"
            + "\"queueItemFields\":{\"contact\":\"ann.lee@example.com\",\"tok\":\"token=abcdefghijklmnop1234\"},"
            + "\"queueFailure\":{\"reasonCode\":\"NO_PO\",\"errorMessage\":\"Ask ann.lee@example.com\"}}";
        var outcome = QueueOutcomeMapper.Map(Run("Completed", RunOutput(terminal, succeeded: false)), full.Redact, secretsOnly.Redact);
        Assert.False(outcome.Succeeded);
        var output = outcome.OutputJson!;
        using var doc = JsonDocument.Parse(output);
        Assert.Equal("ann.lee@example.com", doc.RootElement.GetProperty("result").GetProperty("email").GetString());
        Assert.Equal("ann.lee@example.com", doc.RootElement.GetProperty("fields").GetProperty("contact").GetString());
        Assert.DoesNotContain("REDACTED_EMAIL", output, StringComparison.Ordinal);
        Assert.DoesNotContain("abcdefghijklmnop1234", output, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-abcdefghijklmnopqrstuvwx", output, StringComparison.Ordinal);
        Assert.DoesNotContain("ann.lee@example.com", (outcome.ErrorMessage ?? string.Empty) + (outcome.FailureMessage ?? string.Empty), StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- mapper: declared result

    /// <summary>The declared result is stored under "result" in the new OutputData shape (v 1, outcome Successful).</summary>
    [Fact]
    public void Mapper_StoresTheDeclaredResult()
    {
        var outcome = QueueOutcomeMapper.Map(Run("Completed", RunOutput("{\"queueDeclared\":true,\"queueItemResult\":{\"entry\":\"E1\",\"issues\":[\"none\"]}}")));
        Assert.True(outcome.Succeeded);
        using var doc = JsonDocument.Parse(outcome.OutputJson!);
        Assert.Equal("E1", doc.RootElement.GetProperty("result").GetProperty("entry").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("v").GetInt32());
        Assert.Equal("Successful", doc.RootElement.GetProperty("outcome").GetString());
        Assert.False(doc.RootElement.TryGetProperty("resultError", out _));
    }

    /// <summary>An existing performer that ends after an agent step (output carries a top-level "result") stores NO result.</summary>
    [Fact]
    public void Mapper_AnAgentOutputIsNeverTheItemResult()
    {
        var outcome = QueueOutcomeMapper.Map(Run("Completed", RunOutput("{\"result\":{\"vendor\":\"Acme\"},\"toolCalls\":3}")));
        Assert.True(outcome.Succeeded);
        using var doc = JsonDocument.Parse(outcome.OutputJson!);
        Assert.Equal(2, doc.RootElement.EnumerateObject().Count());
        Assert.False(doc.RootElement.TryGetProperty("result", out _));
        Assert.DoesNotContain("Acme", outcome.OutputJson, StringComparison.Ordinal);
    }

    /// <summary>A Failed or Cancelled run stores no result even when one was declared (its OutputData says only the outcome); a failing End step (Business) keeps what it declared.</summary>
    [Theory]
    [InlineData("Failed")]
    [InlineData("Cancelled")]
    public void Mapper_AFailedItemStoresNoResult(string status)
    {
        var outcome = QueueOutcomeMapper.Map(Run(status, RunOutput("{\"queueDeclared\":true,\"queueItemResult\":{\"entry\":\"E1\"}}")));
        Assert.False(outcome.Succeeded);
        using (var failedDoc = JsonDocument.Parse(outcome.OutputJson!))
        {
            Assert.False(failedDoc.RootElement.TryGetProperty("result", out _));
            Assert.Equal(status, failedDoc.RootElement.GetProperty("outcome").GetString());
        }

        Assert.DoesNotContain("E1", outcome.FailureMessage, StringComparison.Ordinal);

        var failingTerminal = QueueOutcomeMapper.Map(Run("Completed", RunOutput("{\"queueDeclared\":true,\"queueItemResult\":{\"entry\":\"E1\"},\"queueFailure\":{\"reasonCode\":\"NO_PO\"}}", succeeded: false)));
        Assert.False(failingTerminal.Succeeded);
        Assert.Equal("Business", failingTerminal.Category);
        using var businessDoc = JsonDocument.Parse(failingTerminal.OutputJson!);
        Assert.Equal("Failed", businessDoc.RootElement.GetProperty("outcome").GetString());
        Assert.Equal("E1", businessDoc.RootElement.GetProperty("result").GetProperty("entry").GetString());
    }

    /// <summary>A result over 16 KiB is not stored and not cut: the item records RESULT_TOO_LARGE; a result that fits with its OutputData envelope inside 16384 characters is stored whole. A result just under 16 KiB that no longer fits next to the envelope falls back to RESULT_TOO_LARGE (the item is never failed for size).</summary>
    [Fact]
    public void Mapper_CapsTheResultAt16KiB()
    {
        var big = QueueOutcomeMapper.Map(Run("Completed", RunOutput("{\"queueDeclared\":true,\"queueItemResult\":{\"t\":\"" + new string('x', 17 * 1024) + "\"}}")));
        Assert.True(big.Succeeded);
        using var bigDoc = JsonDocument.Parse(big.OutputJson!);
        Assert.Equal("RESULT_TOO_LARGE", bigDoc.RootElement.GetProperty("resultError").GetString());
        Assert.False(bigDoc.RootElement.TryGetProperty("result", out _));

        var fits = QueueOutcomeMapper.Map(Run("Completed", RunOutput("{\"queueDeclared\":true,\"queueItemResult\":{\"t\":\"" + new string('x', 16 * 1024 - 120) + "\"}}")));
        using var fitsDoc = JsonDocument.Parse(fits.OutputJson!);
        Assert.Equal(16 * 1024 - 120, fitsDoc.RootElement.GetProperty("result").GetProperty("t").GetString()!.Length);
        Assert.True(fits.OutputJson!.Length <= 16384);

        var nearlyFull = QueueOutcomeMapper.Map(Run("Completed", RunOutput("{\"queueDeclared\":true,\"queueItemResult\":{\"t\":\"" + new string('x', 16 * 1024 - 20) + "\"}}")));
        Assert.True(nearlyFull.Succeeded);
        using var fullDoc = JsonDocument.Parse(nearlyFull.OutputJson!);
        Assert.Equal("RESULT_TOO_LARGE", fullDoc.RootElement.GetProperty("resultError").GetString());
        Assert.Equal("Successful", fullDoc.RootElement.GetProperty("outcome").GetString());
    }

    /// <summary>Nesting beyond 8 levels, a result that is not an object and an unreadable result are RESULT_INVALID.</summary>
    [Fact]
    public void Mapper_RefusesADeepOrNonObjectResult()
    {
        string Nested(int depth) => string.Concat(Enumerable.Repeat("{\"a\":", depth)) + "1" + new string('}', depth);
        foreach (var (output, expected) in new[]
        {
            ("{\"queueDeclared\":true,\"queueItemResult\":" + Nested(9) + "}", "RESULT_INVALID"),
            ("{\"queueDeclared\":true,\"queueItemResult\":[1,2]}", "RESULT_INVALID"),
            ("{\"queueDeclared\":true,\"queueItemResult\":\"text\"}", "RESULT_INVALID"),
            ("{\"queueDeclared\":true,\"queueItemResult\":null}", "RESULT_INVALID"),
        })
        {
            var outcome = QueueOutcomeMapper.Map(Run("Completed", RunOutput(output)));
            using var doc = JsonDocument.Parse(outcome.OutputJson!);
            Assert.Equal(expected, doc.RootElement.GetProperty("resultError").GetString());
        }

        var eight = QueueOutcomeMapper.Map(Run("Completed", RunOutput("{\"queueDeclared\":true,\"queueItemResult\":" + Nested(8) + "}")));
        using var eightDoc = JsonDocument.Parse(eight.OutputJson!);
        Assert.True(eightDoc.RootElement.TryGetProperty("result", out _));

        // Last node output that is not JSON at all: nothing was declared.
        var plain = QueueOutcomeMapper.Map(Run("Completed", RunOutput("just some text")));
        using var plainDoc = JsonDocument.Parse(plain.OutputJson!);
        Assert.Equal(2, plainDoc.RootElement.EnumerateObject().Count());
    }

    /// <summary>The shared redaction filter is applied to every string value AND every property name at every depth, and control and bidi characters are stripped.</summary>
    [Fact]
    public void Mapper_RedactsEveryValueAndKey_AndStripsControlAndBidi()
    {
        var output = "{\"queueDeclared\":true,\"queueItemResult\":{\"note ACME-42\":\"customer ACME-42\",\"deep\":{\"list\":[\"ACME-42 ok\",{\"k\":\"x\\u202Ey\\u0007z\\u200Bw\"}]},\"n\":5,\"b\":true}}";
        var outcome = QueueOutcomeMapper.Map(Run("Completed", RunOutput(output)), s => s.Replace("ACME-42", "[redacted]", StringComparison.Ordinal));
        Assert.DoesNotContain("ACME-42", outcome.OutputJson, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(outcome.OutputJson!);
        var result = doc.RootElement.GetProperty("result");
        Assert.Equal("customer [redacted]", result.GetProperty("note [redacted]").GetString());
        Assert.Equal("[redacted] ok", result.GetProperty("deep").GetProperty("list")[0].GetString());
        Assert.Equal("xyzw", result.GetProperty("deep").GetProperty("list")[1].GetProperty("k").GetString());
        Assert.Equal(5, result.GetProperty("n").GetInt32());
        Assert.True(result.GetProperty("b").GetBoolean());
    }

    // ---------------------------------------------------------------- shared shape rules

    /// <summary>The node key grammar accepts nodeId#visit forms and refuses spaces, empty ids and over-long keys.</summary>
    [Theory]
    [InlineData("add1#7", true, "add1")]
    [InlineData("add1", true, "add1")]
    [InlineData("add-1.x_y#3.2", true, "add-1.x_y")]
    [InlineData("#7", false, "")]
    [InlineData("add 1#7", false, "")]
    [InlineData("add1#7;DROP", false, "")]
    [InlineData("", false, "")]
    public void NodeKey_Grammar(string key, bool ok, string nodeId)
    {
        Assert.Equal(ok, QueueDispatchRules.TryParseNodeKey(key, out var id));
        if (ok)
        {
            Assert.Equal(nodeId, id);
        }

        Assert.False(QueueDispatchRules.TryParseNodeKey(new string('a', 301), out _));
    }

    /// <summary>Content rules: object only, depth 16, no repeated name, 64 KiB after re-serialisation, stored compact.</summary>
    [Fact]
    public void Content_Rules()
    {
        Assert.Null(QueueDispatchRules.ValidateContent("{ \"b\" : 1 ,\n \"a\" : [ 1 , 2 ] }", QueueDispatchRules.DefaultMaxContentBytes, out var canonical));
        Assert.Equal("{\"b\":1,\"a\":[1,2]}", canonical);
        foreach (var bad in new[] { "[1]", "5", "\"s\"", "null", "{\"a\":1,\"a\":2}", "{\"x\":{\"a\":1,\"a\":2}}", "{}{}", "{\"a\":", "" })
        {
            Assert.Equal(QueueDispatchCodes.ContentInvalid, QueueDispatchRules.ValidateContent(bad, QueueDispatchRules.DefaultMaxContentBytes, out _));
        }

        string Nested(int depth) => string.Concat(Enumerable.Repeat("{\"a\":", depth)) + "1" + new string('}', depth);
        Assert.Null(QueueDispatchRules.ValidateContent(Nested(16), QueueDispatchRules.DefaultMaxContentBytes, out _));
        Assert.Equal(QueueDispatchCodes.ContentInvalid, QueueDispatchRules.ValidateContent(Nested(17), QueueDispatchRules.DefaultMaxContentBytes, out _));
        Assert.Equal(QueueDispatchCodes.ContentTooLarge, QueueDispatchRules.ValidateContent("{\"x\":\"" + new string('a', 70 * 1024) + "\"}", QueueDispatchRules.DefaultMaxContentBytes, out _));
    }

    /// <summary>Labels refuse empty text, control, bidi and zero-width characters and over-long text; ordinary text including accents is fine.</summary>
    [Theory]
    [InlineData("INV-2026/11 éè", true)]
    [InlineData("", false)]
    [InlineData("a\u0007b", false)]
    [InlineData("a‮b", false)]
    [InlineData("a⁦b", false)]
    [InlineData("a​b", false)]
    [InlineData("a﻿b", false)]
    [InlineData("a\u0085b", false)]
    public void Label_Rules(string text, bool ok) => Assert.Equal(ok, QueueDispatchRules.IsSafeLabel(text, 100));
}
