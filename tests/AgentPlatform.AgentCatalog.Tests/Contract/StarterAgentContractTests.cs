// File: StarterAgentContractTests.cs
// Contract tests of the four usable starter templates (document-extractor, validator, classifier-router, summarizer-reporter) in the REAL Agent Harness
// loop (see StarterAgentHarnessKit): the template is loaded with the real AgentTemplateLoader, a scripted model answers, and the real envelope validator
// checks every submission against the template's own output schema with one repair attempt. Proves per template that a good result is accepted in one
// call, that the system instructions and the submit_result schema reach the model, that a bad result gets exactly one repair (and a second bad one ends the
// run ResultInvalid), plus the envelope rules (status vocabulary, a failed envelope needs no result) and the extractor's scanned-document and
// missing-field behaviours. No database and no real model are used.

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Templates;
using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Models;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Contract.StarterAgentHarnessKit;

namespace AgentPlatform.AgentCatalog.Tests.Contract;

/// <summary>Per-template and extractor contract tests; see the file header.</summary>
public sealed class StarterAgentContractTests
{
    private const string DocumentId = "6f0c1d2e-3a4b-4c5d-8e9f-0a1b2c3d4e5f";

    /// <summary>The template ids under test.</summary>
    public static IEnumerable<object[]> TemplateIds() =>
        new[] { "document-extractor", "validator", "classifier-router", "summarizer-reporter", "data-fetcher", "web-navigator" }.Select(id => new object[] { id });

    /// <summary>A realistic task input that satisfies the template's input schema.</summary>
    /// <param name="id">The template id.</param>
    /// <returns>The input JSON.</returns>
    private static string TaskInput(string id) => id switch
    {
        "document-extractor" => "{\"documentRef\":\"" + DocumentId + "\"}",
        "validator" => "{\"subject\":{\"vendorName\":\"Acme\",\"invoiceNumber\":\"INV-1\"},\"rules\":[\"Quantities must not exceed receipts.\"]}",
        "classifier-router" => "{\"item\":\"my card was charged twice\",\"categories\":[{\"id\":\"billing\",\"description\":\"charges\"},{\"id\":\"tech\",\"description\":\"bugs\"}]}",
        "summarizer-reporter" => "{\"inputs\":{\"a\":1},\"audience\":\"approver\",\"format\":\"markdown\"}",
        "data-fetcher" => AgentTemplateLoader.Find("data-fetcher")!.ExampleInputJson!,
        "web-navigator" => AgentTemplateLoader.Find("web-navigator")!.ExampleInputJson!,
        _ => throw new ArgumentOutOfRangeException(nameof(id)),
    };

    /// <summary>A result that satisfies the template's output schema.</summary>
    /// <param name="id">The template id.</param>
    /// <returns>The result JSON.</returns>
    private static string GoodResult(string id) => id switch
    {
        "document-extractor" => ApContractFixtures.ExtractorResultValid,
        "validator" => "{\"verdict\":\"pass\",\"findings\":[]}",
        "classifier-router" => "{\"category\":\"billing\",\"reason\":\"r\"}",
        "summarizer-reporter" => "{\"title\":\"t\",\"body\":\"b\"}",
        "data-fetcher" => "{\"found\":true,\"tables\":[{\"name\":\"erp.PurchaseOrders\",\"columns\":[\"PoNumber\",\"Status\"],\"rowCount\":1,\"truncated\":false,\"rows\":[{\"PoNumber\":\"PO-100001\",\"Status\":\"Open\"}]}],\"notes\":[]}",
        "web-navigator" => "{\"completed\":true,\"values\":{\"invoiceCount\":2},\"rows\":[{\"invoice\":\"INV-1\"},{\"invoice\":\"INV-2\"}],\"finalUrl\":\"https://portal.example.test/invoices\",\"notes\":[]}",
        _ => throw new ArgumentOutOfRangeException(nameof(id)),
    };

    /// <summary>A result that breaks the template's output schema.</summary>
    /// <param name="id">The template id.</param>
    /// <returns>The result JSON.</returns>
    private static string BadResult(string id) => id switch
    {
        "document-extractor" => ApContractFixtures.ExtractorResultInvalid,
        "validator" => "{\"verdict\":\"fail\",\"findings\":[{\"code\":\"QTY_EXCEEDS_RECEIPT\",\"message\":\"m\"}]}",
        "classifier-router" => "{\"category\":\"billing\"}",
        "summarizer-reporter" => "{\"title\":\"t\"}",
        "data-fetcher" => "{\"tables\":[]}",
        "web-navigator" => "{\"values\":{}}",
        _ => throw new ArgumentOutOfRangeException(nameof(id)),
    };

    /// <summary>A valid envelope is accepted at once: one model call, one validation, outcome ResultSubmitted.</summary>
    /// <param name="id">The template id.</param>
    [Theory]
    [MemberData(nameof(TemplateIds))]
    public async Task ValidEnvelope_IsSubmittedInOneModelCall(string id)
    {
        var template = AgentTemplateLoader.Find(id)!;
        var run = await RunAsync(template, TaskInput(id), new[] { Submit(0, Envelope("succeeded", GoodResult(id))) });
        Assert.Equal(HarnessOutcome.ResultSubmitted, run.Result.Outcome);
        Assert.Equal(1, run.Llm.CallCount);
        Assert.Equal(1, run.Validations);
        Assert.Empty(run.Binding.Calls);
    }

    /// <summary>The model sees the template's instructions first and the submit_result tool last, carrying the template's result schema.</summary>
    /// <param name="id">The template id.</param>
    /// <remarks>
    /// Steps:
    /// 1. Run a one-call script and read the first request the model received.
    /// 2. The first System message starts with the template instructions.
    /// 3. The last tool schema is submit_result and names every top-level property of the template output schema (and the validator's code QTY_EXCEEDS_RECEIVED).
    /// </remarks>
    [Theory]
    [MemberData(nameof(TemplateIds))]
    public async Task FirstRequest_CarriesTheInstructions_AndTheSubmitToolWithTheResultSchema(string id)
    {
        var template = AgentTemplateLoader.Find(id)!;
        var run = await RunAsync(template, TaskInput(id), new[] { Submit(0, Envelope("succeeded", GoodResult(id))) });
        var first = run.Llm.ReceivedRequests[0];
        var system = first.Messages!.First(m => m.Role == PromptMessageRole.System);
        Assert.StartsWith(template.Instructions, system.Content, StringComparison.Ordinal);

        var last = first.ToolSchemas[^1];
        using var document = JsonDocument.Parse(last);
        Assert.Equal("submit_result", document.RootElement.GetProperty("name").GetString());
        foreach (var property in JsonNode.Parse(template.OutputSchemaJson!)!["properties"]!.AsObject().Select(p => p.Key))
        {
            Assert.Contains("\"" + property + "\"", last, StringComparison.Ordinal);
        }

        if (id == "validator")
        {
            Assert.Contains("QTY_EXCEEDS_RECEIVED", last, StringComparison.Ordinal);
        }
    }

    /// <summary>A bad result gets one repair: the problems reach the model as a tool message naming invalid_result and $.result, then a good result is accepted.</summary>
    /// <param name="id">The template id.</param>
    [Theory]
    [MemberData(nameof(TemplateIds))]
    public async Task BadThenGood_IsRepairedOnce(string id)
    {
        var template = AgentTemplateLoader.Find(id)!;
        var run = await RunAsync(template, TaskInput(id), new[] { Submit(0, Envelope("succeeded", BadResult(id))), Submit(1, Envelope("succeeded", GoodResult(id))) });
        Assert.Equal(HarnessOutcome.ResultSubmitted, run.Result.Outcome);
        Assert.Equal(2, run.Llm.CallCount);
        Assert.Equal(2, run.Validations);
        var tool = Assert.Single(run.Llm.ReceivedRequests[1].Messages!, m => m.Role == PromptMessageRole.Tool);
        Assert.Contains("invalid_result", tool.Content, StringComparison.Ordinal);
        Assert.Contains("$.result", tool.Content, StringComparison.Ordinal);
    }

    /// <summary>Two bad results in a row end the run ResultInvalid after exactly two model calls (one repair, never a third attempt).</summary>
    /// <param name="id">The template id.</param>
    [Theory]
    [MemberData(nameof(TemplateIds))]
    public async Task BadThenBad_EndsResultInvalid_AfterExactlyTwoModelCalls(string id)
    {
        var template = AgentTemplateLoader.Find(id)!;
        var run = await RunAsync(template, TaskInput(id), new[] { Submit(0, Envelope("succeeded", BadResult(id))), Submit(1, Envelope("succeeded", BadResult(id))) });
        Assert.Equal(HarnessOutcome.ResultInvalid, run.Result.Outcome);
        Assert.Equal(2, run.Llm.CallCount);
        Assert.NotEmpty(run.Result.ResultErrors!);
    }

    /// <summary>An envelope status outside succeeded, needs_review and failed (here "done") is refused, twice, so the run ends ResultInvalid.</summary>
    [Fact]
    public async Task EnvelopeStatusDone_IsRefused()
    {
        var template = AgentTemplateLoader.Find("summarizer-reporter")!;
        var envelope = Envelope("done", GoodResult(template.TemplateId));
        var run = await RunAsync(template, TaskInput(template.TemplateId), new[] { Submit(0, envelope), Submit(1, envelope) });
        Assert.Equal(HarnessOutcome.ResultInvalid, run.Result.Outcome);
        Assert.Equal(2, run.Llm.CallCount);
        Assert.Contains(run.Result.ResultErrors!, e => e.Contains("status", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A failed envelope with no result is accepted (a failure is not an answer).</summary>
    [Fact]
    public async Task FailedEnvelopeWithNoResult_IsAccepted()
    {
        var template = AgentTemplateLoader.Find("document-extractor")!;
        var envelope = Envelope("failed", null, "[{\"code\":\"READ_FAILED\",\"message\":\"The document could not be opened.\"}]");
        var run = await RunAsync(template, TaskInput(template.TemplateId), new[] { Submit(0, envelope) });
        Assert.Equal(HarnessOutcome.ResultSubmitted, run.Result.Outcome);
        Assert.Equal(1, run.Llm.CallCount);
    }

    /// <summary>A scanned document: the model reads it, the tool reports NEEDS_OCR, and the model submits needs_review with documentStatus NEEDS_OCR and the NEEDS_OCR issue (never a made-up invoice).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Script call 1 as read_document with the artifact id from the input documentRef; the tool answers with document status NEEDS_OCR and no rows.
    /// 2. Script call 2 as the needs_review envelope with every required field listed as missing.
    /// 3. Assert the single recorded tool call, that the second request carried the tool result, and the submitted envelope status and issue code.
    /// </remarks>
    [Fact]
    public async Task Extractor_ScannedDocument_SubmitsNeedsReviewWithNeedsOcr()
    {
        var template = AgentTemplateLoader.Find("document-extractor")!;
        var missing = "[\"vendorName\",\"invoiceNumber\",\"currency\",\"lines\",\"subtotal\",\"tax\",\"total\"]";
        var script = new[]
        {
            Calls(0, new ScriptedCall("read_document", "{\"artifactId\":\"" + DocumentId + "\"}")),
            Submit(1, Envelope("needs_review", "{\"documentStatus\":\"NEEDS_OCR\",\"missingFields\":" + missing + "}", "[{\"code\":\"NEEDS_OCR\",\"message\":\"scanned\"}]")),
        };
        var run = await RunAsync(template, TaskInput(template.TemplateId), script,
            "{\"rowCount\":0,\"records\":[],\"document\":{\"status\":\"NEEDS_OCR\",\"pageCount\":2}}");

        Assert.Equal(HarnessOutcome.ResultSubmitted, run.Result.Outcome);
        var call = Assert.Single(run.Binding.Calls);
        Assert.Equal("read_document", call.ToolName);
        using (var arguments = JsonDocument.Parse(call.ArgumentsJson))
        {
            Assert.Equal(DocumentId, arguments.RootElement.GetProperty("artifactId").GetString());
        }

        Assert.Contains(run.Llm.ReceivedRequests[1].Messages!, m => m.Role == PromptMessageRole.Tool && m.Content.Contains("NEEDS_OCR", StringComparison.Ordinal));
        using var submitted = JsonDocument.Parse(run.Result.SubmittedResultJson!);
        Assert.Equal("needs_review", submitted.RootElement.GetProperty("status").GetString());
        Assert.Equal("NEEDS_OCR", submitted.RootElement.GetProperty("issues")[0].GetProperty("code").GetString());
        Assert.False(submitted.RootElement.GetProperty("result").TryGetProperty("invoiceNumber", out _));
    }

    /// <summary>A document missing a field: INCOMPLETE with the field listed and a FIELD_MISSING issue is accepted; the same result without total, documentStatus and missingFields is not.</summary>
    [Fact]
    public async Task Extractor_MissingField_IsAcceptedWhenReported_AndRefusedWhenSilent()
    {
        var template = AgentTemplateLoader.Find("document-extractor")!;
        const string common = "\"vendorName\":\"Acme\",\"invoiceNumber\":\"INV-9\",\"poNumber\":null,\"currency\":\"USD\","
            + "\"lines\":[{\"description\":\"Hose\",\"quantity\":2,\"unitPrice\":10,\"amount\":20}],\"subtotal\":20,\"tax\":1.6";
        var reported = "{" + common + ",\"documentStatus\":\"INCOMPLETE\",\"missingFields\":[\"total\"]}";
        var accepted = await RunAsync(template, TaskInput(template.TemplateId),
            new[] { Submit(0, Envelope("needs_review", reported, "[{\"code\":\"FIELD_MISSING\",\"message\":\"total\",\"field\":\"total\"}]")) });
        Assert.Equal(HarnessOutcome.ResultSubmitted, accepted.Result.Outcome);
        Assert.Equal(1, accepted.Llm.CallCount);

        var silent = Envelope("succeeded", "{" + common + "}");
        var refused = await RunAsync(template, TaskInput(template.TemplateId), new[] { Submit(0, silent), Submit(1, silent) });
        Assert.Equal(HarnessOutcome.ResultInvalid, refused.Result.Outcome);
        Assert.Equal(2, refused.Llm.CallCount);
    }

    /// <summary>The extractor's instructions name the codes the contract uses.</summary>
    [Fact]
    public void Extractor_InstructionsNameTheIssueAndStatusCodes()
    {
        var instructions = AgentTemplateLoader.Find("document-extractor")!.Instructions;
        foreach (var word in new[] { "INCOMPLETE", "FIELD_MISSING", "NEEDS_OCR", "SUSPICIOUS_CONTENT", "needs_review", "documentStatus", "missingFields" })
        {
            Assert.Contains(word, instructions, StringComparison.Ordinal);
        }
    }
}
