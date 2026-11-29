// File: StarterExtractorOverRealPdfTests.cs
// Contract test of the Document Extractor starter template against REAL PDF reading (build-starter-agents, revision 1). The real read_document runtime
// (the composed Runner container: the out-of-process PDF extractor, the encrypted artifact store, the real tool and catalog) reads a lab-style PDF stored as
// the run's artifact; a scripted model then does what the template instructions say with the REAL tool output: for a text invoice it reads the page text
// (the invoice number must be in it), builds the extractor result from the lab invoice data and submits it, and the submission must pass the real envelope
// and output-schema validation of the shipped template (and every submitted line description and amount must appear in the page text or table rows, so
// nothing is made up); for a scanned PDF the tool reports NEEDS_OCR with no records, and the model submits needs_review with documentStatus NEEDS_OCR, which
// the template schema accepts, and never a fabricated invoice. The model is the only stand-in; the harness loop itself is covered in the AgentCatalog contract tests.
// LEFT (queue step 16): this class builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Templates;
using AgentPlatform.AgentContracts;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.DemoLab.InvoiceGenerator;
using AgentPlatform.LlmGateway.Domain;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Documents;

/// <summary>The Document Extractor template over real PDFs read by the real read_document runtime.</summary>
[Collection(PdfWorkerCollection.Name)]
public sealed class StarterExtractorOverRealPdfTests
{
    private sealed record DocumentWorld(DefinitionRig Rig, Guid ToolVersionId) : IAsyncDisposable
    {
        /// <summary>Disposes the rig.</summary>
        public ValueTask DisposeAsync() => Rig.DisposeAsync();

        /// <summary>Runs the real read_document runtime for one artifact.</summary>
        /// <param name="artifactId">The artifact id, passed as the tool argument exactly as a model would.</param>
        /// <returns>The parsed tool result (the call must succeed).</returns>
        public async Task<JsonElement> ReadAsync(Guid artifactId)
        {
            var runtime = Rig.Provider.GetRequiredService<ReadDocumentRuntime>();
            var outcome = await runtime.ReadAsync(
                new ReadDocumentCall(Rig.World.TenantId, Rig.RunId, "node1", ToolVersionId, "{\"artifactId\":\"" + artifactId + "\"}"), default);
            Assert.True(outcome.IsOk, outcome.ErrorCode + ": " + outcome.ErrorMessage);
            return JsonDocument.Parse(outcome.ResultJson!).RootElement.Clone();
        }
    }

    /// <summary>Creates the rig, registers the Documents catalog entry and creates a published read_document tool.</summary>
    /// <returns>The world.</returns>
    private static async Task<DocumentWorld> CreateAsync()
    {
        var rig = await DefinitionRig.CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", "{}"));
        await ReadDocumentRuntimeTests.RegisterDocumentsCatalogAsync(rig.Provider);
        var (_, versionId, _) = await ReadDocumentRuntimeTests.CreateDocumentToolAsync(rig.World, rig.Provider);
        return new DocumentWorld(rig, versionId);
    }

    /// <summary>Stores PDF bytes as the run's artifact through the real artifact writer.</summary>
    /// <param name="rig">The rig.</param>
    /// <param name="bytes">The PDF bytes.</param>
    /// <returns>The artifact id.</returns>
    private static async Task<Guid> StoreAsync(DefinitionRig rig, byte[] bytes)
    {
        var writer = rig.Provider.GetRequiredService<IArtifactWriter>();
        var result = await writer.WriteAsync(new ArtifactWriteRequest(rig.World.TenantId, rig.ProjectId, rig.RunId, NodeKey.FromNodeId("intake"), null, 1, bytes), default);
        return result.ArtifactId ?? throw new InvalidOperationException("The artifact was not written: " + result.UnavailableCode);
    }

    /// <summary>Validates an envelope against the shipped extractor template's output schema with the real envelope validator.</summary>
    /// <param name="envelope">The envelope JSON.</param>
    /// <returns>The problems (empty when accepted).</returns>
    private static IReadOnlyList<string> Problems(string envelope) =>
        ResultEnvelopeSchema.ToLines(ResultEnvelopeSchema.Validate(JsonSchemaValidator.Default, AgentTemplateLoader.Find("document-extractor")!.OutputSchemaJson, envelope));

    /// <summary>A text lab invoice is read, the scripted model extracts it from the real page text, and the submission passes the template schema without any invented value.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Render a lab-style classic invoice, store it as the run's artifact and read it with the real read_document runtime.
    /// 2. The scripted model reads records[0].text and asserts it holds the invoice number, then builds the result from the lab invoice data.
    /// 3. The submission validates against the template output schema.
    /// 4. Every submitted line description and amount appears in the page text or the table cells the tool returned.
    /// </remarks>
    [Fact]
    public async Task TextInvoice_IsReadAndTheExtractionPassesTheTemplateSchema()
    {
        await using var world = await CreateAsync();
        var invoice = LabInvoiceFixtures.Make("classic", 7, 3);
        var read = await world.ReadAsync(await StoreAsync(world.Rig, invoice.Pdf));

        Assert.Equal("OK", read.GetProperty("document").GetProperty("status").GetString());
        var records = read.GetProperty("records");
        var firstPageText = records[0].GetProperty("text").GetString()!;
        Assert.Contains(invoice.Doc.InvoiceNumber, firstPageText, StringComparison.Ordinal);

        var doc = invoice.Doc;
        var result = new JsonObject
        {
            ["vendorName"] = doc.VendorName,
            ["invoiceNumber"] = doc.InvoiceNumber,
            ["poNumber"] = doc.PoNumber,
            ["currency"] = doc.Currency,
            ["lines"] = new JsonArray(doc.Lines.Select(l => (JsonNode)new JsonObject
            {
                ["description"] = l.Description,
                ["quantity"] = l.Qty,
                ["unitPrice"] = l.UnitPrice,
                ["amount"] = l.LineTotal,
            }).ToArray()),
            ["subtotal"] = doc.Subtotal,
            ["tax"] = doc.Tax,
            ["total"] = doc.Total,
            ["documentStatus"] = "OK",
        };
        var envelope = new JsonObject { ["status"] = "succeeded", ["summary"] = "Extracted the invoice.", ["result"] = result }.ToJsonString();
        Assert.Empty(Problems(envelope));

        var pageText = string.Join("\n", records.EnumerateArray().Select(r => r.GetProperty("text").GetString()));
        var cells = records.EnumerateArray()
            .SelectMany(r => r.GetProperty("tables").EnumerateArray())
            .SelectMany(t => t.GetProperty("rows").EnumerateArray())
            .SelectMany(row => row.EnumerateArray().Select(c => c.GetString() ?? string.Empty))
            .ToList();
        foreach (var line in doc.Lines)
        {
            Assert.True(pageText.Contains(line.Description, StringComparison.Ordinal) || cells.Any(c => c.Contains(line.Description, StringComparison.Ordinal)), "line description not in the document: " + line.Description);
            var amount = Fmt.M(line.LineTotal);
            Assert.True(pageText.Contains(amount, StringComparison.Ordinal) || cells.Any(c => c.Contains(amount, StringComparison.Ordinal)), "line amount not in the document: " + amount);
        }
    }

    /// <summary>A scanned PDF reads as NEEDS_OCR with no records, and the model's needs_review submission with documentStatus NEEDS_OCR passes the template schema (no fabricated invoice).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Store a two-page image-only PDF and read it; the tool answers document.status NEEDS_OCR and rowCount 0.
    /// 2. The scripted model reacts to that status only: it submits needs_review with every required field missing and the NEEDS_OCR issue.
    /// 3. The submission validates, and its result has no invoice number, no lines and no totals.
    /// </remarks>
    [Fact]
    public async Task ScannedPdf_IsNeedsOcr_AndTheNeedsReviewSubmissionPassesTheTemplateSchema()
    {
        await using var world = await CreateAsync();
        var read = await world.ReadAsync(await StoreAsync(world.Rig, TestPdfBuilder.Build(new[] { TestPdfBuilder.ScannedPage(), TestPdfBuilder.ScannedPage() })));

        Assert.Equal("NEEDS_OCR", read.GetProperty("document").GetProperty("status").GetString());
        Assert.Equal(0, read.GetProperty("rowCount").GetInt32());

        var status = read.GetProperty("document").GetProperty("status").GetString();
        var missing = new JsonArray("vendorName", "invoiceNumber", "currency", "lines", "subtotal", "tax", "total");
        var envelope = new JsonObject
        {
            ["status"] = status == "NEEDS_OCR" ? "needs_review" : "succeeded",
            ["summary"] = "The document is a scan with no text layer.",
            ["result"] = new JsonObject { ["documentStatus"] = "NEEDS_OCR", ["missingFields"] = missing },
            ["issues"] = new JsonArray(new JsonObject { ["code"] = "NEEDS_OCR", ["message"] = "scanned" }),
        };
        Assert.Empty(Problems(envelope.ToJsonString()));
        var result = envelope["result"]!.AsObject();
        Assert.False(result.ContainsKey("invoiceNumber"));
        Assert.False(result.ContainsKey("lines"));
        Assert.False(result.ContainsKey("total"));
        Assert.Equal("needs_review", envelope["status"]!.GetValue<string>());
    }
}
