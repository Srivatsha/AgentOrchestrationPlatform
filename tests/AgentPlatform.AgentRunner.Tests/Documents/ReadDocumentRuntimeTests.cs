// File: ReadDocumentRuntimeTests.cs
// The built-in read_document operation (build-pdf-document-reading) over the REAL implementations: a real SQL Server database (AGENTPLATFORM_TEST_DATABASE),
// the real composed Runner container (AddAgentRunnerInfrastructureCore, which composes the real out-of-process PDF extractor and its worker executable, ReadDocumentRuntime, the real artifact
// writer and reader with encryption over the Local store, the real catalog writer and reader, and the real tool binding), documents produced by the
// independent TestPdfBuilder, and the real ToolRunNodeExecutor and AgentInvokeNodeExecutor (the latter against an in-process stub provider that speaks the
// Anthropic wire format). The recording session provider is the only double: it lets a test prove that no credential session is ever opened.
// Covered: the end-to-end read (text, a table, metadata, one record per page), scoping (a foreign tenant, another run, another project, an expired, a Pending
// and a random artifact all return byte-identical not-found results; the run's own artifact is the positive control), NEEDS_OCR as a success, an image-only
// page flagged hasText:false, a large result stored as an artifact with the document facts in the summary, argument validation and the tenant never coming
// from arguments, every failure code and its tool.run category, the document facts surviving the tool.run envelope, the agent tool path, promotion of a tool
// with no credential, the catalog registration gate (Available only when the Runner registers the runtime), and that logs hold no document content.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Application.Documents;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Services;
using AgentPlatform.AgentToolkit.Infrastructure.Registry;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Domain;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

namespace AgentPlatform.AgentRunner.Tests.Documents;

/// <summary>A PDF extractor that always answers one failure code, to prove how the runtime maps each code (the extraction itself is proved elsewhere).</summary>
internal sealed class FixedCodeExtractor : IPdfTextExtractor
{
    private readonly string _code;

    /// <summary>Creates the extractor.</summary>
    /// <param name="code">The code every call returns.</param>
    public FixedCodeExtractor(string code) => _code = code;

    /// <inheritdoc/>
    public Task<PdfExtractionResult> ExtractAsync(ReadOnlyMemory<byte> content, PdfExtractionLimits limits, CancellationToken cancellationToken) =>
        Task.FromResult(PdfExtractionResult.Fail(_code));
}

/// <summary>An artifact reader that counts how many times the plaintext of a document was read (the bytes are never read for a refused document).</summary>
internal sealed class RecordingContentReader : IArtifactContentReader
{
    private readonly IArtifactContentReader _inner;
    private int _plaintextReads;

    /// <summary>Creates the recorder.</summary>
    /// <param name="inner">The real reader.</param>
    public RecordingContentReader(IArtifactContentReader inner) => _inner = inner;

    /// <summary>How many times ReadPlaintextAsync was called.</summary>
    public int PlaintextReads => Volatile.Read(ref _plaintextReads);

    /// <inheritdoc/>
    public Task<ArtifactMetadata?> FindReadableAsync(Guid tenantId, Guid artifactId, CancellationToken cancellationToken) => _inner.FindReadableAsync(tenantId, artifactId, cancellationToken);

    /// <inheritdoc/>
    public Task<byte[]> ReadPlaintextAsync(ArtifactMetadata metadata, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _plaintextReads);
        return _inner.ReadPlaintextAsync(metadata, cancellationToken);
    }
}

/// <summary>read_document through the runtime, the tool.run step, the agent path, promotion and catalog registration.</summary>
[Collection(PdfWorkerCollection.Name)]
public sealed class ReadDocumentRuntimeTests
{
    private const string ProjectKey = "sk-test-document-project-0123456789";
    private const string DefaultKey = "sk-test-document-default-0123456789";

    private sealed record DocumentWorld(DefinitionRig Rig, Guid ToolId, Guid ToolVersionId, ToolVersionDefinition Tool, SqlTestSupport.RowSet? Hold = null) : IAsyncDisposable
    {
        public ReadDocumentRuntime Runtime => Rig.Provider.GetRequiredService<ReadDocumentRuntime>();

        /// <summary>Disposes the rig and, for a world that holds the Test Settings lock, removes the provider keys the test set and releases the lock.</summary>
        /// <returns>A task that completes when everything is released.</returns>
        /// <remarks>Steps: 1. Dispose the rig. 2. When a lock is held: delete the tenant's provider keys, then dispose the row set (purges rows, resets and releases the tenant).</remarks>
        public async ValueTask DisposeAsync()
        {
            await Rig.DisposeAsync();
            if (Hold is not null)
            {
                try
                {
                    await ClearProviderKeysAsync(Rig.World.TenantId);
                }
                finally
                {
                    await Hold.DisposeAsync();
                }
            }
        }

        public Task<ReadDocumentOutcome> ReadAsync(string argumentsJson, Guid? runId = null, Guid? tenantId = null) =>
            Runtime.ReadAsync(new ReadDocumentCall(tenantId ?? Rig.World.TenantId, runId ?? Rig.RunId, "node1", ToolVersionId, argumentsJson), default);

        public Task<ReadDocumentOutcome> ReadAsync(Guid artifactId, string extra = "") => ReadAsync("{\"artifactId\":\"" + artifactId + "\"" + extra + "}");
    }

    private static readonly SemaphoreSlim CatalogGate = new(1, 1);
    private static bool _catalogRegistered;

    /// <summary>
    /// Registers the Documents catalog entry through the real registration service, as the Runner does at start. It is done once per test process: the entry is
    /// idempotent, and repeating its catalog transaction in every test would only add lock traffic against other tests that write the connectors tables.
    /// </summary>
    /// <param name="provider">The composed container.</param>
    internal static async Task RegisterDocumentsCatalogAsync(IServiceProvider provider)
    {
        await CatalogGate.WaitAsync();
        try
        {
            if (_catalogRegistered)
            {
                return;
            }

            await using var scope = provider.CreateAsyncScope();
            var definition = scope.ServiceProvider.GetRequiredService<IConnectorDefinitionSource>().GetDefinitions().Single(d => d.ConnectorType == "Documents");
            await scope.ServiceProvider.GetRequiredService<IConnectorRegistrationService>().RegisterAsync(definition, default);
            _catalogRegistered = true;
        }
        finally
        {
            CatalogGate.Release();
        }
    }

    internal static async Task<(Guid ToolId, Guid VersionId, ToolVersionDefinition Tool)> CreateDocumentToolAsync(World world, IServiceProvider provider, string connectorType = "Documents", string? name = null)
    {
        var schema = provider.GetRequiredService<IConnectorDefinitionSource>().GetDefinitions().Single(d => d.ConnectorType == "Documents").Operations.Single().InputSchemaJson;
        var toolId = await world.Author.Tools.CreateToolAsync(new CreateToolRequest(null, name ?? FixedTestData.UniqueName("read-pdf"), "Reads a PDF document."), default);
        var versionId = await world.Author.Tools.SaveDraftVersionAsync(
            toolId, new ToolDraft(connectorType, "{}", schema, ToolSideEffect.ReadOnly, null, null, "read_document", null), default);
        var rowVersion = (await world.Approver.ToolReader.GetVersionsAsync(world.TenantId, new[] { versionId }, default)).Single().RowVersion;
        await world.Approver.Tools.PublishToolVersionAsync(versionId, rowVersion);
        var tool = (await world.Approver.ToolReader.GetVersionsAsync(world.TenantId, new[] { versionId }, default)).Single();
        return (toolId, versionId, tool);
    }

    /// <summary>Builds the document world: the rig, the Documents catalog entry and one published Documents tool.</summary>
    /// <param name="configure">Extra configuration for the container.</param>
    /// <param name="replace">A hook to override registrations.</param>
    /// <param name="lockSettings">True for a test that sets provider keys: the world then lives in Test Settings under its lock (a tenant-wide key cannot be shared in Test Main).</param>
    /// <returns>The document world; dispose it to release everything.</returns>
    /// <remarks>Steps: 1. Optionally take the Test Settings lock and build its world. 2. Build the rig in that world. 3. Register the catalog and publish the tool. 4. On failure release the lock.</remarks>
    private static async Task<DocumentWorld> CreateAsync(Dictionary<string, string?>? configure = null, Action<IServiceCollection>? replace = null, bool lockSettings = false)
    {
        var held = lockSettings ? await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestSettings) : null;
        try
        {
            var world = held is null ? null : await CreateLockedWorldAsync(held);
            var rig = await DefinitionRig.CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", "{}"), configure: configure, replace: replace, existingWorld: world);
            await RegisterDocumentsCatalogAsync(rig.Provider);
            var (toolId, versionId, tool) = await CreateDocumentToolAsync(rig.World, rig.Provider);
            return new DocumentWorld(rig, toolId, versionId, tool, held);
        }
        catch
        {
            if (held is not null)
            {
                await held.DisposeAsync();
            }

            throw;
        }
    }

    private static async Task<Guid> StoreAsync(DefinitionRig rig, byte[] bytes, Guid? runId = null, Guid? projectId = null, Guid? tenantId = null)
    {
        var writer = rig.Provider.GetRequiredService<IArtifactWriter>();
        var result = await writer.WriteAsync(new ArtifactWriteRequest(tenantId ?? rig.World.TenantId, projectId ?? rig.ProjectId, runId ?? rig.RunId, NodeKey.FromNodeId("intake"), null, 1, bytes), default);
        return result.ArtifactId ?? throw new InvalidOperationException("The artifact was not written: " + result.UnavailableCode);
    }

    private static JsonElement Parse(ReadDocumentOutcome outcome)
    {
        Assert.True(outcome.IsOk, outcome.ErrorCode + ": " + outcome.ErrorMessage);
        return JsonDocument.Parse(outcome.ResultJson!).RootElement;
    }

    private static byte[] InvoicePdf() => TestPdfBuilder.Invoice(new PdfBuildOptions { Title = "Invoice March", Author = "Acme Billing", Producer = "TestWriter 1.0", Created = "D:20260301090000Z" });

    // ---- the end-to-end read ----

    /// <summary>An invoice stored as the run's artifact is read end to end: one record per page with text and the table, document facts, and no credential session.</summary>
    [Fact]
    public async Task Invoice_IsReadEndToEnd()
    {
        await using var world = await CreateAsync();
        var id = await StoreAsync(world.Rig, InvoicePdf());

        var result = Parse(await world.ReadAsync(id));

        Assert.Equal(1, result.GetProperty("rowCount").GetInt32());
        Assert.True(result.GetProperty("untrusted").GetBoolean());
        var page = result.GetProperty("records")[0];
        Assert.Equal(1, page.GetProperty("page").GetInt32());
        Assert.True(page.GetProperty("hasText").GetBoolean());
        Assert.Contains("Invoice INV-1001 from Acme Supplies Ltd", page.GetProperty("text").GetString(), StringComparison.Ordinal);
        var rows = page.GetProperty("tables")[0].GetProperty("rows");
        Assert.Equal(4, rows.GetArrayLength());
        Assert.Equal("Widget", rows[1][0].GetString());
        Assert.Equal("99.99", rows[3][2].GetString());
        var document = result.GetProperty("document");
        Assert.Equal("OK", document.GetProperty("status").GetString());
        Assert.Equal(1, document.GetProperty("pageCount").GetInt32());
        Assert.Equal(1, document.GetProperty("pagesRead").GetInt32());
        Assert.False(document.GetProperty("truncated").GetBoolean());
        Assert.Equal("Invoice March", document.GetProperty("metadata").GetProperty("title").GetString());
        Assert.Equal("Acme Billing", document.GetProperty("metadata").GetProperty("author").GetString());
        Assert.Equal("TestWriter 1.0", document.GetProperty("metadata").GetProperty("producer").GetString());
        Assert.Empty(world.Rig.Sessions.Opens);
    }

    /// <summary>A scanned document is a SUCCESS with status NEEDS_OCR, the page count, no page text and the fixed message.</summary>
    [Fact]
    public async Task ScannedDocument_IsNeedsOcr_AsASuccess()
    {
        await using var world = await CreateAsync();
        var id = await StoreAsync(world.Rig, TestPdfBuilder.Build(new[] { TestPdfBuilder.ScannedPage(), TestPdfBuilder.ScannedPage(), TestPdfBuilder.ScannedPage() }));

        var result = Parse(await world.ReadAsync(id));

        Assert.Equal(0, result.GetProperty("rowCount").GetInt32());
        Assert.Equal(0, result.GetProperty("records").GetArrayLength());
        var document = result.GetProperty("document");
        Assert.Equal("NEEDS_OCR", document.GetProperty("status").GetString());
        Assert.Equal(3, document.GetProperty("pageCount").GetInt32());
        Assert.Equal(DocumentReadingCodes.MessageFor(DocumentReadingCodes.NeedsOcr), document.GetProperty("message").GetString());
    }

    /// <summary>A document with a text page and a scanned page is OK and the scanned page's record says hasText:false.</summary>
    [Fact]
    public async Task MixedDocument_FlagsTheImageOnlyPage()
    {
        await using var world = await CreateAsync();
        var id = await StoreAsync(world.Rig, TestPdfBuilder.Build(new[] { TestPdfBuilder.TextPage("Real text"), TestPdfBuilder.ScannedPage(), TestPdfBuilder.TextPage("More text") }));

        var result = Parse(await world.ReadAsync(id));

        Assert.Equal("OK", result.GetProperty("document").GetProperty("status").GetString());
        var records = result.GetProperty("records");
        Assert.Equal(new[] { true, false, true }, records.EnumerateArray().Select(r => r.GetProperty("hasText").GetBoolean()).ToArray());
        Assert.Equal(0, records[1].GetProperty("charCount").GetInt32());
    }

    /// <summary>maxPages lowers the page cap and sets truncated; a huge maxPages cannot raise the platform cap; includeTables false removes the tables.</summary>
    [Fact]
    public async Task MaxPagesAndIncludeTables_OnlyLower()
    {
        await using var world = await CreateAsync();
        var id = await StoreAsync(world.Rig, TestPdfBuilder.Build(Enumerable.Range(1, 12).Select(i => i == 1 ? TestPdfBuilder.InvoicePage() : TestPdfBuilder.TextPage("page " + i)).ToList()));

        var lowered = Parse(await world.ReadAsync(id, ",\"maxPages\":3,\"includeTables\":false"));
        var raised = Parse(await world.ReadAsync(id, ",\"maxPages\":100000"));

        Assert.Equal(3, lowered.GetProperty("rowCount").GetInt32());
        Assert.True(lowered.GetProperty("document").GetProperty("truncated").GetBoolean());
        Assert.Equal(12, lowered.GetProperty("document").GetProperty("pageCount").GetInt32());
        Assert.Equal(0, lowered.GetProperty("records")[0].GetProperty("tables").GetArrayLength());
        Assert.Equal(12, raised.GetProperty("rowCount").GetInt32());
        Assert.False(raised.GetProperty("document").GetProperty("truncated").GetBoolean());
        Assert.Equal(1, raised.GetProperty("records")[0].GetProperty("tables").GetArrayLength());
    }

    /// <summary>More than 50 page records go to the encrypted artifact store: the model gets a summary with a 50-record sample, the artifact reference and the document facts, and the stored artifact holds every page.</summary>
    [Fact]
    public async Task LargeResult_IsStoredAsAnArtifact_WithDocumentFactsInTheSummary()
    {
        await using var world = await CreateAsync();
        var id = await StoreAsync(world.Rig, TestPdfBuilder.Build(Enumerable.Range(1, 60).Select(i => TestPdfBuilder.TextPage("Page " + i + " LAST-MARK-" + i)).ToList()));

        var result = Parse(await world.ReadAsync(id));

        Assert.Equal(60, result.GetProperty("rowCount").GetInt32());
        Assert.Equal(50, result.GetProperty("sample").GetArrayLength());
        var artifactId = result.GetProperty("artifactId").GetGuid();
        Assert.False(result.TryGetProperty("records", out _));
        Assert.DoesNotContain("LAST-MARK-60", result.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(60, result.GetProperty("document").GetProperty("pageCount").GetInt32());
        Assert.Equal("OK", result.GetProperty("document").GetProperty("status").GetString());

        var reader = world.Rig.Provider.GetRequiredService<IArtifactContentReader>();
        var stored = await reader.FindReadableAsync(world.Rig.World.TenantId, artifactId, default);
        Assert.NotNull(stored);
        Assert.Equal(world.Rig.RunId, stored!.RunId);
        Assert.Equal(world.Rig.ProjectId, stored.ProjectId);
        using var document = JsonDocument.Parse(await reader.ReadPlaintextAsync(stored, default));
        Assert.Equal(60, document.RootElement.GetProperty("records").GetArrayLength());
        Assert.Contains("LAST-MARK-60", document.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    // ---- scoping ----

    /// <summary>The same scoping as read_artifact: a foreign tenant's, another run's, another project's, an expired, a Pending and a random artifact all give byte-identical not-found results; the run's own is the positive control.</summary>
    [Fact]
    public async Task Scoping_EveryOtherCaseIsTheIdenticalNotFound()
    {
        await using var world = await CreateAsync();
        var rig = world.Rig;
        var pdf = InvoicePdf();
        var (_, otherRun) = await SeedRunAsync(rig.World, rig.ProjectId);
        var sameProjectOtherRun = await StoreAsync(rig, pdf, runId: otherRun);
        var foreign = await CreateForeignWorldAsync();
        var (foreignProject, foreignRun) = await SeedRunAsync(foreign, null);
        var foreignArtifact = await StoreAsync(rig, pdf, runId: foreignRun, projectId: foreignProject, tenantId: foreign.TenantId);
        var (otherProject, otherProjectRun) = await SeedRunAsync(rig.World, null);
        var otherProjectArtifact = await StoreAsync(rig, pdf, runId: rig.RunId, projectId: otherProject);
        var expired = await StoreAsync(rig, pdf);
        await ExecAsync("UPDATE artifacts.Artifacts SET ExpiresAt = CreatedAt WHERE ArtifactId = @A;", ("@A", expired));
        var pending = Guid.NewGuid();
        await rig.Provider.GetRequiredService<IArtifactMetadataStore>().InsertPendingAsync(
            new NewArtifactRow(pending, rig.World.TenantId, rig.ProjectId, rig.RunId, Guid.NewGuid(), null, 10, 1, DateTime.UtcNow.AddDays(1)), default);
        var own = await StoreAsync(rig, pdf);

        var outcomes = new List<ReadDocumentOutcome>();
        foreach (var id in new[] { sameProjectOtherRun, foreignArtifact, otherProjectArtifact, expired, pending, Guid.NewGuid() })
        {
            outcomes.Add(await world.ReadAsync(id));
        }

        Assert.All(outcomes, o =>
        {
            Assert.False(o.IsOk);
            Assert.Equal(DocumentReadingCodes.DocumentNotFound, o.ErrorCode);
        });
        Assert.Single(outcomes.Select(o => (o.ErrorCode, o.ErrorMessage, o.Kind, o.ResultJson)).Distinct());
        Assert.True((await world.ReadAsync(own)).IsOk);

        // The same through the tool binding: the Harness-facing bytes are identical for every case too.
        var binding = BindingFor(world);
        var bytes = new List<string>();
        foreach (var id in new[] { sameProjectOtherRun, foreignArtifact, otherProjectArtifact, expired, pending, Guid.NewGuid() })
        {
            var call = await binding.InvokeAsync(new ToolInvocationRequest(rig.RunId, "call-1", world.Tool.ToolName, "{\"artifactId\":\"" + id + "\"}"), default);
            Assert.False(call.Succeeded);
            Assert.Equal(ToolInvocationErrorKind.Refused, call.ErrorKind);
            bytes.Add(call.ResultJson);
        }

        Assert.Single(bytes.Distinct());
        Assert.Contains("DOCUMENT_NOT_FOUND", bytes[0], StringComparison.Ordinal);
    }

    /// <summary>The tenant and the project can never come from the arguments: any key beyond artifactId, maxPages and includeTables is refused, and the run's tenant (not an argument) decides what is found.</summary>
    [Fact]
    public async Task Arguments_AreStrict_AndNeverNameATenant()
    {
        await using var world = await CreateAsync();
        var id = await StoreAsync(world.Rig, InvoicePdf());
        var foreign = await CreateForeignWorldAsync();

        foreach (var bad in new[]
        {
            "{\"artifactId\":\"" + id + "\",\"tenantId\":\"" + foreign.TenantId + "\"}",
            "{\"artifactId\":\"" + id + "\",\"projectId\":\"" + world.Rig.ProjectId + "\"}",
            "{\"artifactId\":\"" + id + "\",\"path\":\"C:/x.pdf\"}",
            "{\"artifactId\":\"" + id + "\",\"url\":\"http://127.0.0.1/x.pdf\"}",
            "{\"artifactId\":\"not-a-guid\"}",
            "{\"artifactId\":\"" + Guid.Empty + "\"}",
            "{\"artifactId\":\"" + id + "\",\"maxPages\":0}",
            "{\"artifactId\":\"" + id + "\",\"maxPages\":\"3\"}",
            "{\"artifactId\":\"" + id + "\",\"includeTables\":\"yes\"}",
            "{}",
            "[]",
        })
        {
            var outcome = await world.ReadAsync(bad);
            Assert.False(outcome.IsOk, bad);
            Assert.Equal("invalid_arguments", outcome.ErrorCode);
        }

        // The binding applies the pinned schema first (additionalProperties false, artifactId required).
        var binding = BindingFor(world);
        var refused = await binding.InvokeAsync(new ToolInvocationRequest(world.Rig.RunId, "c", world.Tool.ToolName, "{\"artifactId\":\"" + id + "\",\"tenantId\":\"" + foreign.TenantId + "\"}"), default);
        Assert.Equal(ToolInvocationErrorKind.Refused, refused.ErrorKind);

        // An artifact id of another tenant, asked for as a run of THIS tenant, is simply not found (the tenant is the run's).
        var (foreignProject, foreignRun) = await SeedRunAsync(foreign, null);
        var foreignArtifact = await StoreAsync(world.Rig, InvoicePdf(), runId: foreignRun, projectId: foreignProject, tenantId: foreign.TenantId);
        Assert.Equal(DocumentReadingCodes.DocumentNotFound, (await world.ReadAsync(foreignArtifact)).ErrorCode);
    }

    // ---- failures ----

    /// <summary>Each bad document returns its stable code and fixed text, and nothing from the file reaches the message: not a PDF, damaged, truncated, password protected.</summary>
    [Fact]
    public async Task BadDocuments_ReturnTheirStableCodes()
    {
        await using var world = await CreateAsync();
        var full = InvoicePdf();
        var cases = new (string Name, byte[] Bytes, string Code)[]
        {
            ("html", Encoding.ASCII.GetBytes("<html>SECRET-FILE-CONTENT.pdf</html>"), DocumentReadingCodes.NotAPdf),
            ("garbage", Encoding.ASCII.GetBytes("%PDF-1.4\nSECRET-GARBAGE-CONTENT " + new string('G', 3000)), DocumentReadingCodes.InvalidPdf),
            ("truncated", full[..(full.Length / 2)], DocumentReadingCodes.InvalidPdf),
            ("encrypted", TestPdfBuilder.Invoice(new PdfBuildOptions { UserPassword = "pw-SECRET" }), DocumentReadingCodes.PdfEncrypted),
        };

        foreach (var (name, bytes, code) in cases)
        {
            var outcome = await world.ReadAsync(await StoreAsync(world.Rig, bytes));
            Assert.False(outcome.IsOk, name);
            Assert.Equal(code, outcome.ErrorCode);
            Assert.Equal(DocumentReadingCodes.MessageFor(code), outcome.ErrorMessage);
            Assert.Equal(ReadDocumentFailureKind.Refused, outcome.Kind);
            Assert.DoesNotContain("SECRET", outcome.ErrorMessage, StringComparison.Ordinal);
        }
    }

    /// <summary>A document over the (lowered) size cap is DOCUMENT_TOO_LARGE before its bytes are read; configuration can lower the cap but a bigger value changes nothing.</summary>
    [Fact]
    public async Task OversizedDocument_IsTooLarge()
    {
        await using var small = await CreateAsync(new Dictionary<string, string?> { ["DocumentReading:MaxInputBytes"] = "2048" });
        var bigPdf = TestPdfBuilder.Build(Enumerable.Range(1, 40).Select(i => TestPdfBuilder.TextPage("Padding text for page number " + i + new string('.', 200))).ToList());
        Assert.True(bigPdf.Length > 2048);
        var tooLarge = await small.ReadAsync(await StoreAsync(small.Rig, bigPdf));
        Assert.Equal(DocumentReadingCodes.DocumentTooLarge, tooLarge.ErrorCode);
        Assert.Equal(ReadDocumentFailureKind.Refused, tooLarge.Kind);

        await using var raised = await CreateAsync(new Dictionary<string, string?> { ["DocumentReading:MaxInputBytes"] = "999999999999" });
        Assert.True((await raised.ReadAsync(await StoreAsync(raised.Rig, bigPdf))).IsOk);
    }

    /// <summary>
    /// A parse that times out is PARSE_TIMEOUT, a tool failure that is not Transient (a retry of the same file would not help). The extractor here is a
    /// DELIBERATE fake that answers PARSE_TIMEOUT at once: this test is about how the runtime, the binding and tool.run MAP the code. The real timeout (a
    /// killed worker process) is proved in PdfWorkerIsolationTests.
    /// </summary>
    [Fact]
    public async Task ParseTimeout_IsAToolFailure_NotTransient()
    {
        await using var world = await CreateAsync(replace: services => services.AddSingleton<IPdfTextExtractor>(new FixedCodeExtractor(DocumentReadingCodes.ParseTimeout)));
        var id = await StoreAsync(world.Rig, InvoicePdf());

        var outcome = await world.ReadAsync(id);

        Assert.Equal(DocumentReadingCodes.ParseTimeout, outcome.ErrorCode);
        Assert.Equal(ReadDocumentFailureKind.Failed, outcome.Kind);
        var call = await BindingFor(world).InvokeAsync(new ToolInvocationRequest(world.Rig.RunId, "c", world.Tool.ToolName, "{\"artifactId\":\"" + id + "\"}"), default);
        Assert.False(call.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.TargetRejected, call.ErrorKind);
        var run = await ExecutorOf(world.Rig).ExecuteAsync(Ctx(world, "{\"artifactId\":\"" + id + "\"}"), default);
        Assert.Equal(NodeExecutionStatus.Failed, run.Status);
        Assert.Equal(NodeErrorCategory.ToolFailure, run.ErrorCategory);
        Assert.StartsWith("PARSE_TIMEOUT:", run.ErrorMessage);
    }

    /// <summary>PARSE_FAILED (the isolated parser crashed or hit its memory limit) and DOCUMENT_RUNTIME_UNAVAILABLE (no worker on this host) are tool failures with fixed text, never Transient; the tool.run step is a ToolFailure. The extractor is a deliberate fake: the real crash is the next test.</summary>
    [Fact]
    public async Task ParseFailed_AndRuntimeUnavailable_AreToolFailures_NotTransient()
    {
        foreach (var code in new[] { DocumentReadingCodes.ParseFailed, DocumentReadingCodes.RuntimeUnavailable })
        {
            await using var world = await CreateAsync(replace: services => services.AddSingleton<IPdfTextExtractor>(new FixedCodeExtractor(code)));
            var id = await StoreAsync(world.Rig, InvoicePdf());

            var outcome = await world.ReadAsync(id);

            Assert.Equal(code, outcome.ErrorCode);
            Assert.Equal(DocumentReadingCodes.MessageFor(code), outcome.ErrorMessage);
            Assert.Equal(ReadDocumentFailureKind.Failed, outcome.Kind);
            var call = await BindingFor(world).InvokeAsync(new ToolInvocationRequest(world.Rig.RunId, "c", world.Tool.ToolName, "{\"artifactId\":\"" + id + "\"}"), default);
            Assert.False(call.Succeeded);
            Assert.Equal(ToolInvocationErrorKind.TargetRejected, call.ErrorKind);
            var run = await ExecutorOf(world.Rig).ExecuteAsync(Ctx(world, "{\"artifactId\":\"" + id + "\"}"), default);
            Assert.Equal(NodeExecutionStatus.Failed, run.Status);
            Assert.Equal(NodeErrorCategory.ToolFailure, run.ErrorCategory);
            Assert.StartsWith(code + ":", run.ErrorMessage);
        }
    }

    /// <summary>A real stack-overflow document (a page tree 100,000 levels deep) read through the real runtime and the real worker: a non-Transient failure with fixed text, no worker text in the logs, and a valid document read right after.</summary>
    [WorkerFact]
    public async Task HostileDocument_EndToEnd_IsAFixedFailure_AndTheNextReadWorks()
    {
        await using var world = await CreateAsync();
        var hostile = await StoreAsync(world.Rig, HostilePdfs.Build("pagetree-deep", 100000));

        var outcome = await world.ReadAsync(hostile);

        Assert.False(outcome.IsOk);
        Assert.Contains(outcome.ErrorCode, new[] { DocumentReadingCodes.ParseFailed, DocumentReadingCodes.InvalidPdf, DocumentReadingCodes.ParseTimeout });
        Assert.NotEqual(ReadDocumentFailureKind.Transient, outcome.Kind);
        Assert.Equal(DocumentReadingCodes.MessageFor(outcome.ErrorCode!), outcome.ErrorMessage);
        var logs = string.Join('\n', world.Rig.Logs.Lines);
        Assert.DoesNotContain("Stack overflow", logs, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Ugly" + "Toad", logs, StringComparison.Ordinal);
        Assert.True((await world.ReadAsync(await StoreAsync(world.Rig, InvoicePdf()))).IsOk);
    }

    /// <summary>The size check happens BEFORE the bytes are read: for an over-cap document the artifact's plaintext is never requested (a recording reader proves it); for an in-cap document it is requested exactly once.</summary>
    [Fact]
    public async Task OversizedDocument_IsRefusedBeforeItsBytesAreRead()
    {
        await using var world = await CreateAsync(new Dictionary<string, string?> { ["DocumentReading:MaxInputBytes"] = "2048" });
        var bigPdf = TestPdfBuilder.Build(Enumerable.Range(1, 40).Select(i => TestPdfBuilder.TextPage("Padding text for page number " + i + new string('.', 200))).ToList());
        Assert.True(bigPdf.Length > 2048);
        var smallPdf = TestPdfBuilder.Build(new[] { TestPdfBuilder.TextPage("tiny") });
        Assert.True(smallPdf.Length < 2048, "the small document must be under the cap: " + smallPdf.Length);
        var big = await StoreAsync(world.Rig, bigPdf);
        var small = await StoreAsync(world.Rig, smallPdf);
        var reader = new RecordingContentReader(world.Rig.Provider.GetRequiredService<IArtifactContentReader>());
        var runtime = new ReadDocumentRuntime(
            reader, world.Rig.Provider.GetRequiredService<IRunAttributionReader>(), world.Rig.Provider.GetRequiredService<IPdfTextExtractor>(),
            world.Rig.Provider.GetRequiredService<IResultArtifactSink>(), world.Rig.Provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<DocumentReadingOptions>>(),
            world.Rig.Provider.GetRequiredService<ILogger<ReadDocumentRuntime>>());

        var refused = await runtime.ReadAsync(new ReadDocumentCall(world.Rig.World.TenantId, world.Rig.RunId, "n", world.ToolVersionId, "{\"artifactId\":\"" + big + "\"}"), default);

        Assert.Equal(DocumentReadingCodes.DocumentTooLarge, refused.ErrorCode);
        Assert.Equal(0, reader.PlaintextReads);
        var accepted = await runtime.ReadAsync(new ReadDocumentCall(world.Rig.World.TenantId, world.Rig.RunId, "n", world.ToolVersionId, "{\"artifactId\":\"" + small + "\"}"), default);
        Assert.True(accepted.IsOk, accepted.ErrorCode);
        Assert.Equal(1, reader.PlaintextReads);
    }

    /// <summary>Concurrent reads through the runtime on a two-slot extractor, released together by a barrier: the number of workers alive at once never passes two (by the extractor's own record and by counting real processes), and every call completes with a result.</summary>
    [WorkerFact]
    public async Task ConcurrentReads_NeverExceedTheWorkerLimit_AndAllComplete()
    {
        var recorder = new WorkerRecorder();
        await using var world = await CreateAsync(replace: services => services.AddSingleton<IPdfTextExtractor>(WorkerTestKit.Create(slots: 2, recorder: recorder, slotWait: TimeSpan.FromSeconds(20))));
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(await StoreAsync(world.Rig, TestPdfBuilder.Invoice()));
        }

        using var barrier = new Barrier(ids.Count);
        var peakProcesses = 0;
        using var stop = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                peakProcesses = Math.Max(peakProcesses, WorkerTestKit.RunningWorkers());
                await Task.Delay(10);
            }
        });

        var outcomes = await Task.WhenAll(ids.Select(id => Task.Run(() =>
        {
            barrier.SignalAndWait();
            return world.ReadAsync(id);
        })));
        stop.Cancel();
        await sampler;

        Assert.All(outcomes, o => Assert.True(o.IsOk, o.ErrorCode));
        Assert.Equal(5, recorder.Started.Count);
        Assert.True(recorder.MaxAlive <= 2, "alive at once: " + recorder.MaxAlive);
        Assert.True(peakProcesses <= 2, "real worker processes at once: " + peakProcesses);
    }

    /// <summary>The binding of a runner built without the document runtime refuses the tool with a fixed code and runs nothing.</summary>
    [Fact]
    public async Task BindingWithoutTheRuntime_RefusesTheTool()
    {
        await using var world = await CreateAsync();
        var id = await StoreAsync(world.Rig, InvoicePdf());
        var binding = new PinnedToolBinding(new[] { new PinnedTool(world.Tool) }, "node1", world.Rig.Provider.GetRequiredService<IConnectorRegistry>(), world.Rig.Sessions, world.Rig.Provider.GetRequiredService<ILogger<ReadDocumentRuntimeTests>>());

        var call = await binding.InvokeAsync(new ToolInvocationRequest(world.Rig.RunId, "c", world.Tool.ToolName, "{\"artifactId\":\"" + id + "\"}"), default);

        Assert.False(call.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Refused, call.ErrorKind);
        Assert.Contains(PinnedToolBinding.DocumentRuntimeUnavailableCode, call.ResultJson, StringComparison.Ordinal);
    }

    // ---- tool.run ----

    private static ToolRunNodeExecutor ExecutorOf(DefinitionRig rig) => rig.Provider.GetServices<INodeExecutor>().OfType<ToolRunNodeExecutor>().Single();

    private static PinnedToolBinding BindingFor(DocumentWorld world) => new(
        new[] { new PinnedTool(world.Tool) }, "node1", world.Rig.Provider.GetRequiredService<IConnectorRegistry>(), world.Rig.Sessions,
        world.Rig.Provider.GetRequiredService<ILogger<ReadDocumentRuntimeTests>>(), null, new DocumentRunContext(world.Rig.World.TenantId, world.Runtime));

    private static NodeContext Ctx(DocumentWorld world, string arguments, string nodeId = "read1") =>
        new(world.Rig.RunId, world.Rig.World.TenantId, nodeId, "tool.run",
            new Dictionary<string, string> { ["ToolId"] = world.ToolId.ToString(), ["ToolVersionId"] = world.ToolVersionId.ToString(), ["Arguments"] = arguments },
            NodeVisitCount: 1, PreviousOutputPayloadJson: null, ExternalEventPayloadJson: null);

    /// <summary>The tool.run envelope carries the document facts as summary.document and the page records as the sample; no credential session was opened.</summary>
    [Fact]
    public async Task ToolRun_EnvelopeCarriesTheDocumentFacts()
    {
        await using var world = await CreateAsync();
        var id = await StoreAsync(world.Rig, InvoicePdf());

        var result = await ExecutorOf(world.Rig).ExecuteAsync(Ctx(world, "{\"artifactId\":\"" + id + "\"}"), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = JsonDocument.Parse(result.OutputPayloadJson!).RootElement;
        Assert.Equal(1, output.GetProperty("rowCount").GetInt32());
        var document = output.GetProperty("summary").GetProperty("document");
        Assert.Equal("OK", document.GetProperty("status").GetString());
        Assert.Equal(1, document.GetProperty("pageCount").GetInt32());
        Assert.Equal(1, document.GetProperty("pagesRead").GetInt32());
        Assert.False(document.GetProperty("truncated").GetBoolean());
        Assert.Equal("Invoice March", document.GetProperty("metadata").GetProperty("title").GetString());
        Assert.Contains("Total due: 174.99 USD", output.GetProperty("sample")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Equal(JsonValueKind.Null, output.GetProperty("artifactRef").ValueKind);
        Assert.Empty(world.Rig.Sessions.Opens);
    }

    /// <summary>NEEDS_OCR is a successful step whose envelope says so (status, page count and message in summary.document), with no sample.</summary>
    [Fact]
    public async Task ToolRun_NeedsOcrEnvelope()
    {
        await using var world = await CreateAsync();
        var id = await StoreAsync(world.Rig, TestPdfBuilder.Build(new[] { TestPdfBuilder.ScannedPage(), TestPdfBuilder.ScannedPage() }));

        var result = await ExecutorOf(world.Rig).ExecuteAsync(Ctx(world, "{\"artifactId\":\"" + id + "\"}"), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = JsonDocument.Parse(result.OutputPayloadJson!).RootElement;
        var document = output.GetProperty("summary").GetProperty("document");
        Assert.Equal("NEEDS_OCR", document.GetProperty("status").GetString());
        Assert.Equal(2, document.GetProperty("pageCount").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(document.GetProperty("message").GetString()));
        Assert.Equal(0, output.GetProperty("sample").GetArrayLength());
    }

    /// <summary>A large document keeps its facts in the summary of the stored form of the envelope, beside the artifact reference and the 50-record sample.</summary>
    [Fact]
    public async Task ToolRun_LargeDocumentEnvelope_KeepsTheFactsBesideTheArtifactRef()
    {
        await using var world = await CreateAsync();
        var id = await StoreAsync(world.Rig, TestPdfBuilder.Build(Enumerable.Range(1, 55).Select(i => TestPdfBuilder.TextPage("Page " + i)).ToList()));

        var result = await ExecutorOf(world.Rig).ExecuteAsync(Ctx(world, "{\"artifactId\":\"" + id + "\",\"maxPages\":52}"), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = JsonDocument.Parse(result.OutputPayloadJson!).RootElement;
        Assert.Equal(52, output.GetProperty("rowCount").GetInt32());
        Assert.Equal(50, output.GetProperty("sample").GetArrayLength());
        Assert.NotEqual(JsonValueKind.Null, output.GetProperty("artifactRef").ValueKind);
        var document = output.GetProperty("summary").GetProperty("document");
        Assert.Equal(55, document.GetProperty("pageCount").GetInt32());
        Assert.Equal(52, document.GetProperty("pagesRead").GetInt32());
        Assert.True(document.GetProperty("truncated").GetBoolean());
    }

    /// <summary>tool.run failure categories: a missing document, a non-PDF, a damaged and a password-protected file are Validation (never retried); a bad argument is Validation too.</summary>
    [Fact]
    public async Task ToolRun_RefusalsAreValidation()
    {
        await using var world = await CreateAsync();
        var html = await StoreAsync(world.Rig, Encoding.ASCII.GetBytes("<html></html>"));
        var encrypted = await StoreAsync(world.Rig, TestPdfBuilder.Invoice(new PdfBuildOptions { UserPassword = "x" }));

        foreach (var (args, code) in new[]
        {
            ("{\"artifactId\":\"" + Guid.NewGuid() + "\"}", DocumentReadingCodes.DocumentNotFound),
            ("{\"artifactId\":\"" + html + "\"}", DocumentReadingCodes.NotAPdf),
            ("{\"artifactId\":\"" + encrypted + "\"}", DocumentReadingCodes.PdfEncrypted),
            ("{\"artifactId\":\"" + html + "\",\"url\":\"http://x\"}", "invalid_arguments"),
        })
        {
            var result = await ExecutorOf(world.Rig).ExecuteAsync(Ctx(world, args), default);
            Assert.Equal(NodeExecutionStatus.Failed, result.Status);
            Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
            Assert.StartsWith(code + ":", result.ErrorMessage);
            Assert.Equal(code, JsonDocument.Parse(result.OutputPayloadJson!).RootElement.GetProperty("errorCode").GetString());
        }
    }

    /// <summary>Logs hold ids, counts and codes only: no document text, no metadata value and no file content, across successes and failures.</summary>
    [Fact]
    public async Task Logs_HoldNoDocumentContent()
    {
        await using var world = await CreateAsync();
        await world.ReadAsync(await StoreAsync(world.Rig, InvoicePdf()));
        await world.ReadAsync(await StoreAsync(world.Rig, Encoding.ASCII.GetBytes("%PDF-1.4\nLOGLEAK-GARBAGE " + new string('G', 2000))));
        await world.ReadAsync(await StoreAsync(world.Rig, TestPdfBuilder.Invoice(new PdfBuildOptions { UserPassword = "LOGLEAK-PW" })));

        var text = string.Join('\n', world.Rig.Logs.Lines);

        Assert.Contains("read_document", text, StringComparison.Ordinal);
        foreach (var secret in new[] { "Acme Supplies", "174.99", "Invoice March", "Acme Billing", "TestWriter", "LOGLEAK" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }
    }

    // ---- the agent path ----

    private static List<string> ToolResultsOf(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("messages").EnumerateArray()
            .Where(m => m.GetProperty("content").ValueKind == JsonValueKind.Array)
            .SelectMany(m => m.GetProperty("content").EnumerateArray())
            .Where(b => b.GetProperty("type").GetString() == "tool_result")
            .Select(b => b.GetProperty("content").GetString() ?? string.Empty)
            .ToList();
    }

    /// <summary>An agent run that pins the Documents tool is offered it (and read_artifact), calls it with an artifact id and receives the page records and the document facts; no credential session is opened.</summary>
    [Fact]
    public async Task AgentPath_OffersAndRunsTheDocumentTool()
    {
        var toolName = string.Empty;
        var artifactText = string.Empty;
        await using var stub = await StubProviderServer.StartAsync((_, request) =>
        {
            var results = ToolResultsOf(request.Body);
            if (results.Count == 0)
            {
                return (200, "{\"content\":[{\"type\":\"tool_use\",\"id\":\"toolu_doc\",\"name\":\"" + toolName + "\",\"input\":{\"artifactId\":\"" + artifactText + "\"}}],\"stop_reason\":\"tool_use\",\"usage\":{\"input_tokens\":50,\"output_tokens\":20}}");
            }

            return (200, "{\"content\":[{\"type\":\"text\",\"text\":\"Invoice read.\"}],\"stop_reason\":\"end_turn\",\"usage\":{\"input_tokens\":70,\"output_tokens\":9}}");
        });
        await using var world = await CreateAsync(new Dictionary<string, string?>
        {
            ["LlmGateway:ProviderKeys:KeyEncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["LlmGateway:Anthropic:BaseAddress"] = stub.BaseAddress.ToString(),
            ["LlmRouting:ModelAliases:standard:0:ProviderId"] = "anthropic",
            ["LlmRouting:ModelAliases:standard:0:ModelId"] = "claude-sonnet-5-5",
        }, lockSettings: true);
        toolName = world.Tool.ToolName;
        artifactText = (await StoreAsync(world.Rig, InvoicePdf())).ToString();
        await using (var scope = world.Rig.Provider.CreateAsyncScope())
        {
            var keys = scope.ServiceProvider.GetRequiredService<IProviderKeyAdminService>();
            await keys.SetAsync(new ProviderKeyScope(world.Rig.World.TenantId, null), "anthropic", DefaultKey, world.Rig.World.Author.UserId, default);
            await keys.SetAsync(new ProviderKeyScope(world.Rig.World.TenantId, world.Rig.ProjectId), "anthropic", ProjectKey, world.Rig.World.Author.UserId, default);
        }

        var (agentId, versionId) = await CreateAgentAsync(world.Rig.World, "You read invoices with the tool.", "standard", 6, 16000, new[] { world.ToolVersionId });
        var executor = world.Rig.Provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single();

        var result = await executor.ExecuteAsync(Context(world.Rig.RunId, world.Rig.World.TenantId, agentId, versionId, "Read the invoice."), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = JsonDocument.Parse(result.OutputPayloadJson!).RootElement;
        Assert.Equal(1, output.GetProperty("toolCallCount").GetInt32());
        Assert.Equal(0, output.GetProperty("refusedToolCalls").GetInt32());
        Assert.Equal("succeeded", output.GetProperty("toolCalls")[0].GetProperty("outcome").GetString());
        Assert.Equal(2, stub.Requests.Count);
        Assert.Contains(toolName, stub.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("read_artifact", stub.Requests[0].Body, StringComparison.Ordinal);
        var delivered = JsonDocument.Parse(Assert.Single(ToolResultsOf(stub.Requests[1].Body))).RootElement;
        Assert.Equal("OK", delivered.GetProperty("document").GetProperty("status").GetString());
        Assert.Contains("Invoice INV-1001", delivered.GetProperty("records")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Empty(world.Rig.Sessions.Opens);
    }

    /// <summary>The agent path with a document of more than 50 pages: the first tool result is the summary with an artifact id, the stub's SECOND turn calls read_artifact with that id and gets page 60, and the model's third turn ends the run.</summary>
    [Fact]
    public async Task AgentPath_LargeDocument_IsPagedThroughReadArtifact_ToPage60()
    {
        var toolName = string.Empty;
        var artifactText = string.Empty;
        await using var stub = await StubProviderServer.StartAsync((_, request) =>
        {
            var results = ToolResultsOf(request.Body);
            if (results.Count == 0)
            {
                return (200, "{\"content\":[{\"type\":\"tool_use\",\"id\":\"toolu_doc\",\"name\":\"" + toolName + "\",\"input\":{\"artifactId\":\"" + artifactText + "\"}}],\"stop_reason\":\"tool_use\",\"usage\":{\"input_tokens\":50,\"output_tokens\":20}}");
            }

            if (results.Count == 1)
            {
                var stored = JsonDocument.Parse(results[0]).RootElement.GetProperty("artifactId").GetString();
                return (200, "{\"content\":[{\"type\":\"tool_use\",\"id\":\"toolu_page\",\"name\":\"read_artifact\",\"input\":{\"artifactId\":\"" + stored + "\",\"offset\":50,\"limit\":10}}],\"stop_reason\":\"tool_use\",\"usage\":{\"input_tokens\":60,\"output_tokens\":20}}");
            }

            return (200, "{\"content\":[{\"type\":\"text\",\"text\":\"Done.\"}],\"stop_reason\":\"end_turn\",\"usage\":{\"input_tokens\":70,\"output_tokens\":9}}");
        });
        await using var world = await CreateAsync(new Dictionary<string, string?>
        {
            ["LlmGateway:ProviderKeys:KeyEncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["LlmGateway:Anthropic:BaseAddress"] = stub.BaseAddress.ToString(),
            ["LlmRouting:ModelAliases:standard:0:ProviderId"] = "anthropic",
            ["LlmRouting:ModelAliases:standard:0:ModelId"] = "claude-sonnet-5-5",
        }, lockSettings: true);
        toolName = world.Tool.ToolName;
        artifactText = (await StoreAsync(world.Rig, TestPdfBuilder.Build(Enumerable.Range(1, 60).Select(i => TestPdfBuilder.TextPage("Page " + i + " PAGE-MARK-" + i)).ToList()))).ToString();
        await using (var scope = world.Rig.Provider.CreateAsyncScope())
        {
            var keys = scope.ServiceProvider.GetRequiredService<IProviderKeyAdminService>();
            await keys.SetAsync(new ProviderKeyScope(world.Rig.World.TenantId, null), "anthropic", DefaultKey, world.Rig.World.Author.UserId, default);
            await keys.SetAsync(new ProviderKeyScope(world.Rig.World.TenantId, world.Rig.ProjectId), "anthropic", ProjectKey, world.Rig.World.Author.UserId, default);
        }

        var (agentId, versionId) = await CreateAgentAsync(world.Rig.World, "You read documents with the tools.", "standard", 8, 16000, new[] { world.ToolVersionId });
        var executor = world.Rig.Provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single();

        var result = await executor.ExecuteAsync(Context(world.Rig.RunId, world.Rig.World.TenantId, agentId, versionId, "Read page 60."), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal(3, stub.Requests.Count);
        var results = ToolResultsOf(stub.Requests[2].Body);
        Assert.Equal(2, results.Count);
        var summary = JsonDocument.Parse(results[0]).RootElement;
        Assert.Equal(60, summary.GetProperty("rowCount").GetInt32());
        Assert.Equal(50, summary.GetProperty("sample").GetArrayLength());
        Assert.DoesNotContain("PAGE-MARK-60", results[0], StringComparison.Ordinal);
        var paged = JsonDocument.Parse(results[1]).RootElement;
        Assert.Equal(10, paged.GetProperty("returned").GetInt32());
        Assert.Contains("PAGE-MARK-60", results[1], StringComparison.Ordinal);
        Assert.Equal(60, paged.GetProperty("records")[9].GetProperty("page").GetInt32());
        Assert.Empty(world.Rig.Sessions.Opens);
    }

    // ---- NEEDS_OCR only when the whole document was read ----

    /// <summary>200 scanned pages followed by a text page: the page cap hides the text page, so the result is OK with truncated:true and zero-text page records, never NEEDS_OCR (the document is not known to be a scan).</summary>
    [Fact]
    public async Task ScannedPagesThenText_BeyondThePageCap_IsOkAndTruncated_NotNeedsOcr()
    {
        await using var world = await CreateAsync();
        var pages = Enumerable.Range(1, 200).Select(_ => TestPdfBuilder.ScannedPage()).Append(TestPdfBuilder.TextPage("Invoice total 5")).ToList();
        var id = await StoreAsync(world.Rig, TestPdfBuilder.Build(pages));

        var result = Parse(await world.ReadAsync(id));

        var document = result.GetProperty("document");
        Assert.Equal("OK", document.GetProperty("status").GetString());
        Assert.True(document.GetProperty("truncated").GetBoolean());
        Assert.Equal(201, document.GetProperty("pageCount").GetInt32());
        Assert.Equal(200, document.GetProperty("pagesRead").GetInt32());
        Assert.False(document.TryGetProperty("message", out _));
        Assert.Equal(200, result.GetProperty("rowCount").GetInt32());
        Assert.All(result.GetProperty("sample").EnumerateArray(), r => Assert.False(r.GetProperty("hasText").GetBoolean()));
    }

    /// <summary>maxPages:1 over a document whose first page is a scan and whose second page has text: OK, truncated:true, the scanned page is listed with hasText:false; the same document read in full has a text layer.</summary>
    [Fact]
    public async Task MaxPagesOne_OverAMixedDocument_IsOkAndTruncated_NotNeedsOcr()
    {
        await using var world = await CreateAsync();
        var id = await StoreAsync(world.Rig, TestPdfBuilder.Build(new[] { TestPdfBuilder.ScannedPage(), TestPdfBuilder.TextPage("Real text on page two") }));

        var limited = Parse(await world.ReadAsync(id, ",\"maxPages\":1"));
        var full = Parse(await world.ReadAsync(id));

        Assert.Equal("OK", limited.GetProperty("document").GetProperty("status").GetString());
        Assert.True(limited.GetProperty("document").GetProperty("truncated").GetBoolean());
        Assert.Equal(1, limited.GetProperty("rowCount").GetInt32());
        Assert.False(limited.GetProperty("records")[0].GetProperty("hasText").GetBoolean());
        Assert.Equal("OK", full.GetProperty("document").GetProperty("status").GetString());
        Assert.True(full.GetProperty("records")[1].GetProperty("hasText").GetBoolean());
    }

    /// <summary>A document with only a few pages but more than 64 KiB of text goes to the artifact store (the size rule, not the 50-record rule): the model gets the summary and an artifact id, and the stored artifact holds both pages.</summary>
    [Fact]
    public async Task FewPages_OverSixtyFourKiB_AreStoredAsAnArtifact()
    {
        await using var world = await CreateAsync();
        var line = string.Join(' ', Enumerable.Repeat("lorem", 330));
        var pages = Enumerable.Range(1, 2).Select(p => new PageSpec(Enumerable.Range(0, 20).Select(i => new TextItem(10, 780 - (i * 15), line + " p" + p)).ToList())).ToList();
        var id = await StoreAsync(world.Rig, TestPdfBuilder.Build(pages));

        var result = Parse(await world.ReadAsync(id));

        Assert.Equal(2, result.GetProperty("rowCount").GetInt32());
        Assert.False(result.TryGetProperty("records", out _));
        var artifactId = result.GetProperty("artifactId").GetGuid();
        var reader = world.Rig.Provider.GetRequiredService<IArtifactContentReader>();
        var stored = await reader.FindReadableAsync(world.Rig.World.TenantId, artifactId, default);
        Assert.NotNull(stored);
        var bytes = await reader.ReadPlaintextAsync(stored!, default);
        Assert.True(bytes.Length > 64 * 1024, "stored document is " + bytes.Length + " bytes");
        using var document = JsonDocument.Parse(bytes);
        Assert.Equal(2, document.RootElement.GetProperty("records").GetArrayLength());
        Assert.True(result.GetProperty("untrusted").GetBoolean());
    }

    // ---- who may publish ----

    /// <summary>
    /// The help page and test guide say no second person is needed to publish a Documents tool, and that the publisher still needs the tools.publish
    /// permission. Proved both ways: a person who holds tools.publish creates, saves and publishes THEIR OWN Documents tool version (the maker-checker rule applies
    /// only to tools that write or hold a credential scope) and uses it at once; a person without tools.publish is refused by permission, not by maker-checker.
    /// </summary>
    [Fact]
    public async Task OnePerson_WithPublishPermission_CanPublishTheirOwnDocumentsTool()
    {
        await using var world = await CreateAsync();
        // One person with both permissions (what the Admin and Project Owner roles hold): the Author persona alone cannot publish, the Approver alone cannot create.
        var publisher = AgentInvokeTestSupport.ActAs(world.Rig.World.TenantId, world.Rig.World.Author.UserId, AgentInvokeTestSupport.AuthorCodes.Append("tools.publish").ToArray());
        var schema = world.Rig.Provider.GetRequiredService<IConnectorDefinitionSource>().GetDefinitions().Single(d => d.ConnectorType == "Documents").Operations.Single().InputSchemaJson;
        var toolId = await publisher.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("own-pdf"), "Reads a PDF document."), default);
        var versionId = await publisher.Tools.SaveDraftVersionAsync(toolId, new ToolDraft("Documents", "{}", schema, ToolSideEffect.ReadOnly, null, null, "read_document", null), default);
        var rowVersion = (await publisher.ToolReader.GetVersionsAsync(world.Rig.World.TenantId, new[] { versionId }, default)).Single().RowVersion;

        await Assert.ThrowsAsync<AgentPlatform.AgentCatalog.Domain.Exceptions.AgentCatalogAuthorizationException>(() => world.Rig.World.Author.Tools.PublishToolVersionAsync(versionId, rowVersion));
        await publisher.Tools.PublishToolVersionAsync(versionId, rowVersion);

        var tool = (await publisher.ToolReader.GetVersionsAsync(world.Rig.World.TenantId, new[] { versionId }, default)).Single();
        var own = world with { ToolId = toolId, ToolVersionId = versionId, Tool = tool };
        var artifact = await StoreAsync(world.Rig, InvoicePdf());
        var run = await ExecutorOf(world.Rig).ExecuteAsync(Ctx(own, "{\"artifactId\":\"" + artifact + "\"}"), default);
        Assert.Equal(NodeExecutionStatus.Succeeded, run.Status);
    }

    // ---- promotion and the catalog ----

    /// <summary>A Documents tool (no credential target or scope) is accepted by promotion in a tool.run node and in an agent's pinned tools, with nothing declared for the credential Broker; a spelling variant of the connector type is refused (no runtime for it).</summary>
    [Fact]
    public async Task Promotion_AcceptsTheDocumentTool_AndRefusesSpellingVariants()
    {
        await using var world = await CreateAsync();
        var w = world.Rig.World;
        var registry = new RegistryPromotionKit(w.TenantId, w.Held);
        await using var _ = registry;

        var (workflowId, versionId) = await registry.SaveToolRunWorkflowAsync(w.Author.UserId, new Dictionary<string, string> { ["ToolId"] = world.ToolId.ToString(), ["ToolVersionId"] = world.ToolVersionId.ToString() });
        Assert.Empty((await registry.GetCheckAsync(workflowId, versionId)).Issues);
        await registry.PromoteAsync(versionId, w.Approver.UserId);
        Assert.Empty(await registry.DeclaredScopesAsync(versionId));

        var (agentId, agentVersion) = await CreateAgentAsync(w, "agent", null, 5, 8000, new[] { world.ToolVersionId });
        var (agentWorkflow, agentWorkflowVersion) = await registry.SaveAgentWorkflowAsync(w.Author.UserId, agentId, agentVersion, "task");
        Assert.Empty((await registry.GetCheckAsync(agentWorkflow, agentWorkflowVersion)).Issues);
        await registry.PromoteAsync(agentWorkflowVersion, w.Approver.UserId);

        // The SQL catalog lookup is case-insensitive, so "documents" saves and publishes; the exact, ordinal runtime rule refuses it at promotion.
        var (variantToolId, variantVersionId, _) = await CreateDocumentToolAsync(w, world.Rig.Provider, connectorType: "documents");
        var (variantWorkflow, variantVersion) = await registry.SaveToolRunWorkflowAsync(w.Author.UserId, new Dictionary<string, string> { ["ToolId"] = variantToolId.ToString(), ["ToolVersionId"] = variantVersionId.ToString() });
        var check = await registry.GetCheckAsync(variantWorkflow, variantVersion);
        Assert.Contains(check.Issues, i => i.Code == "OPERATION_NOT_AVAILABLE");
        var refused = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() => registry.PromoteAsync(variantVersion, w.Approver.UserId));
        Assert.Contains(refused.Issues, i => i.Code == "OPERATION_NOT_AVAILABLE");
    }

    /// <summary>The registration gate: the Documents catalog entry is written as Available only through a Runner registry that reports the type; a registry without it refuses the entry, and the composed Runner registry reports it but creates no connector for it.</summary>
    [Fact]
    public async Task CatalogRegistration_RequiresTheRunnerToRegisterTheRuntime()
    {
        await using var world = await CreateAsync();
        await using var scope = world.Rig.Provider.CreateAsyncScope();
        var definition = scope.ServiceProvider.GetRequiredService<IConnectorDefinitionSource>().GetDefinitions().Single(d => d.ConnectorType == "Documents");
        var registry = world.Rig.Provider.GetRequiredService<IConnectorRegistry>();

        Assert.Contains("Documents", registry.GetRegisteredConnectorTypes());
        Assert.Contains("HttpApi", registry.GetRegisteredConnectorTypes());
        Assert.Throws<KeyNotFoundException>(() => registry.CreateConnector("Documents"));
        Assert.Equal("Available", await ScalarAsync("SELECT Status FROM connectors.ConnectorOperations WHERE ConnectorType = N'Documents' AND OperationKey = N'read_document'"));

        var withoutDocuments = new ConnectorRegistrationService(
            scope.ServiceProvider.GetRequiredService<IConnectorCatalogStore>(),
            new InMemoryConnectorRegistry(new Dictionary<string, Func<IToolConnector>>(StringComparer.Ordinal) { ["HttpApi"] = () => throw new InvalidOperationException() }),
            scope.ServiceProvider.GetRequiredService<ILogger<ConnectorRegistrationService>>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => withoutDocuments.RegisterAsync(definition, default));
    }

    /// <summary>The decorator adds Documents once, keeps the inner types, and delegates everything else.</summary>
    [Fact]
    public void Decorator_ReportsDocumentsOnce_AndDelegatesTheRest()
    {
        var inner = new InMemoryConnectorRegistry(new Dictionary<string, Func<IToolConnector>>(StringComparer.Ordinal) { ["HttpApi"] = () => new AgentInvokeTestSupport.RecordingConnector(), ["Documents"] = () => new AgentInvokeTestSupport.RecordingConnector() });
        var decorated = new DocumentsAwareConnectorRegistry(inner);

        Assert.Equal(new[] { "Documents", "HttpApi" }, decorated.GetRegisteredConnectorTypes().OrderBy(t => t, StringComparer.Ordinal).ToArray());
        Assert.IsType<AgentInvokeTestSupport.RecordingConnector>(decorated.CreateConnector("HttpApi"));
        Assert.Throws<KeyNotFoundException>(() => decorated.CreateConnector("Documents"));
        Assert.Throws<KeyNotFoundException>(() => decorated.CreateConnector("Other"));
    }
}
