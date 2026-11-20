// File: ReadDocumentRuntime.cs
// The Runner's runtime for the built-in "read document" operation (build-pdf-document-reading): connector type Documents, operation read_document. It
// runs inside the node activity (the tool.run step and the agent tool path both reach it through PinnedToolBinding), never in orchestration code, and
// has no credential, no URL and no file path: the only thing it reads is an artifact of the current run, through IArtifactContentReader.
//
// SCOPING (the same rule as ReadArtifactTool and ArtifactRefResolver): the artifact must be in the run's tenant (taken from the validated run context,
// never from the arguments), belong to the run's own project (read from the run's own records) and to THIS run, be Committed and not expired. Every other
// case - foreign tenant, other run, other project, expired, Pending, deleted, random id, or an unreadable object - returns the IDENTICAL DOCUMENT_NOT_FOUND
// result, so a guessed or foreign id learns nothing.
//
// FLOW: validate the arguments strictly -> scope the artifact -> read the bytes -> hand them to IPdfTextExtractor with limits that configuration can only
// lower -> shape one record per page through ResultShaper (at most 1,000 records; more than 50 records or 64 KiB goes to the encrypted artifact store
// through IResultArtifactSink, and the model receives a summary and a sample) -> add the document-level facts as a "document" object.
//
// RESULT: {rowCount, truncated, untrusted:true, records:[{page, text, hasText, tables:[{rows:[[cell]]}], charCount}], document:{status, pageCount, pagesRead,
// truncated, metadata:{title, author, created, producer}, message?}} inline, or the ResultShaper summary with "untrusted" and a "document" object added when it
// is stored. "untrusted":true is always present: everything in text, tables and metadata is DATA taken from the document, never an instruction to the model.
// status is OK or NEEDS_OCR. NEEDS_OCR is reported ONLY when the WHOLE document was read and no page has a text layer: it then has no page records and a
// fixed message (success, not an error). When a cap (pages, characters) stopped the read before the end, the later pages are unseen, so the result is OK with
// truncated:true and the zero-text pages that were read (hasText:false), never NEEDS_OCR. A document with some text pages and some image-only pages is OK
// and its image-only pages have hasText:false.
//
// FAILURES carry a stable code and fixed model-safe text only (never a library message, a path or document text): DOCUMENT_NOT_FOUND, NOT_A_PDF, INVALID_PDF,
// PDF_ENCRYPTED, DOCUMENT_TOO_LARGE (refused, never retried) and, as tool failures that are NOT Transient (a retry of the same file will not help),
// PARSE_TIMEOUT, PARSE_FAILED (the isolated parser process crashed, hit its memory limit or returned an unusable answer) and DOCUMENT_RUNTIME_UNAVAILABLE
// (the parser worker cannot be started on this host). The parse itself runs in a separate worker process (OutOfProcessPdfTextExtractor).
// Logs carry ids, counts and codes only.

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentRunner.Application.Documents;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>One read_document call to run.</summary>
/// <param name="TenantId">The run's tenant (from the validated run context).</param>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The graph node id.</param>
/// <param name="ToolVersionId">The pinned tool version (recorded on a stored result artifact).</param>
/// <param name="ArgumentsJson">The caller's arguments (already checked against the tool's input schema).</param>
public sealed record ReadDocumentCall(Guid TenantId, Guid RunId, string NodeId, Guid ToolVersionId, string ArgumentsJson);

/// <summary>What a tool binding needs to run read_document for one node visit.</summary>
/// <param name="TenantId">The run's tenant (from the validated run context).</param>
/// <param name="Runtime">The document runtime.</param>
public sealed record DocumentRunContext(Guid TenantId, ReadDocumentRuntime Runtime);

/// <summary>How a read_document call ended when it did not succeed.</summary>
public enum ReadDocumentFailureKind
{
    /// <summary>No failure.</summary>
    None = 0,

    /// <summary>The call was refused: bad arguments, no such document, or a document this platform will not read. Never retried.</summary>
    Refused = 1,

    /// <summary>The read failed (timeout, storage). A tool failure, never mapped to Transient for a timeout.</summary>
    Failed = 2,

    /// <summary>The artifact store was momentarily unreachable; a retry can help.</summary>
    Transient = 3
}

/// <summary>The outcome of one read_document call.</summary>
/// <param name="ResultJson">The JSON handed to the model on success, else null.</param>
/// <param name="ErrorCode">The stable code on failure, else null.</param>
/// <param name="ErrorMessage">Fixed model-safe text on failure, else null.</param>
/// <param name="Kind">How the call failed.</param>
public sealed record ReadDocumentOutcome(string? ResultJson, string? ErrorCode, string? ErrorMessage, ReadDocumentFailureKind Kind)
{
    /// <summary>True when the call produced a result.</summary>
    public bool IsOk => ResultJson is not null;

    /// <summary>Builds a refusal.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The outcome, with the code's fixed text.</returns>
    public static ReadDocumentOutcome Refuse(string code) => new(null, code, DocumentReadingCodes.MessageFor(code), ReadDocumentFailureKind.Refused);

    /// <summary>Builds a failure.</summary>
    /// <param name="code">The code.</param>
    /// <param name="kind">How it failed.</param>
    /// <returns>The outcome, with the code's fixed text.</returns>
    public static ReadDocumentOutcome Fail(string code, ReadDocumentFailureKind kind) => new(null, code, DocumentReadingCodes.MessageFor(code), kind);
}

/// <summary>Runs the built-in read_document operation.</summary>
public sealed class ReadDocumentRuntime
{
    /// <summary>Code: the artifact store could not be read right now.</summary>
    public const string DocumentUnavailableCode = "DOCUMENT_UNAVAILABLE";

    /// <summary>Code: the arguments are not valid for read_document.</summary>
    public const string InvalidArgumentsCode = "invalid_arguments";

    private readonly IArtifactContentReader _reader;
    private readonly IRunAttributionReader _attribution;
    private readonly IPdfTextExtractor _extractor;
    private readonly IResultArtifactSink _sink;
    private readonly DocumentReadingOptions _options;
    private readonly ILogger<ReadDocumentRuntime> _logger;
    private readonly AgentPlatform.EmailIntake.Application.IIntakeArtifactReadPolicy? _intakeAccess;

    /// <summary>Creates the runtime.</summary>
    /// <param name="reader">Reads and decrypts artifacts (the only source of document bytes).</param>
    /// <param name="attribution">The run's own project, from its records.</param>
    /// <param name="extractor">The PDF adapter.</param>
    /// <param name="sink">Stores a large result as an artifact.</param>
    /// <param name="options">The document-reading limits (configuration can only lower the platform maxima).</param>
    /// <param name="logger">Logger (ids, counts and codes only).</param>
    public ReadDocumentRuntime(
        IArtifactContentReader reader, IRunAttributionReader attribution, IPdfTextExtractor extractor, IResultArtifactSink sink,
        IOptions<DocumentReadingOptions> options, ILogger<ReadDocumentRuntime> logger, AgentPlatform.EmailIntake.Application.IIntakeArtifactReadPolicy? intakeAccess = null)
    {
        _intakeAccess = intakeAccess;
        _reader = reader;
        _attribution = attribution;
        _extractor = extractor;
        _sink = sink;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Reads one document.</summary>
    /// <param name="call">The call; tenant and run come from the validated run context.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The result, or a refusal or failure with a stable code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the arguments strictly (artifactId; optional maxPages from 1, lowered only; optional includeTables); anything else is invalid_arguments.
    /// 2. Find the artifact in the run's tenant, readable (Committed, not expired); require the same run (or, for an email attachment, the run started for its
    ///    message or holding its grant, build-email-intake Q1) and the run's own project. Every failure is the identical DOCUMENT_NOT_FOUND.
    ///    A zip, png or jpeg artifact (a browser trace or screenshot, or an image attachment) is also DOCUMENT_NOT_FOUND, before any byte is read.
    /// 3. Refuse a document over the size cap before reading its bytes (DOCUMENT_TOO_LARGE), using the row's own size.
    /// 4. Read the plaintext through the artifact reader (a missing object is DOCUMENT_NOT_FOUND; any other read failure is DOCUMENT_UNAVAILABLE).
    /// 5. Extract with the clamped limits; a failure code maps to a refusal (NOT_A_PDF, INVALID_PDF, PDF_ENCRYPTED, DOCUMENT_TOO_LARGE) or a tool
    ///    failure (PARSE_TIMEOUT, PARSE_FAILED, DOCUMENT_RUNTIME_UNAVAILABLE; none of them Transient).
    /// 6. Build one record per page and shape them; a result with no text layer is NEEDS_OCR with no records only when the whole document was read
    ///    (otherwise it is OK, truncated, with the zero-text page records).
    /// 7. Store a large result as an artifact and return the summary; add the untrusted flag and the document object to either form.
    /// </remarks>
    public async Task<ReadDocumentOutcome> ReadAsync(ReadDocumentCall call, CancellationToken cancellationToken)
    {
        if (!TryParseArguments(call.ArgumentsJson, out var artifactId, out var maxPages, out var includeTables))
        {
            return new ReadDocumentOutcome(null, InvalidArgumentsCode, "Provide artifactId (a GUID), and optionally maxPages (1 or more) and includeTables (true or false).", ReadDocumentFailureKind.Refused);
        }

        ArtifactMetadata? metadata;
        try
        {
            metadata = await _reader.FindReadableAsync(call.TenantId, artifactId, cancellationToken).ConfigureAwait(false);
            var attribution = await _attribution.GetAsync(call.TenantId, call.RunId, cancellationToken).ConfigureAwait(false);
            // build-email-intake Q1: an email attachment (owned by an intake message) is readable by the run started for that message or holding its grant.
            // EI-R10: the run's own artifact is matched only when no intake message owns it (never through the Guid.Empty RunId of an intake artifact).
            var reachable = metadata is not null && ((metadata.IntakeMessageId is null && metadata.RunId == call.RunId)
                || (metadata.IntakeMessageId is { } messageId && _intakeAccess is not null && await _intakeAccess.MayReadAsync(call.TenantId, call.RunId, messageId, cancellationToken).ConfigureAwait(false)));
            if (metadata is null || metadata.TenantId != call.TenantId || !reachable || metadata.ProjectId != attribution.ProjectId)
            {
                metadata = null;
            }
        }
        catch (InvalidOperationException)
        {
            // An unknown run for this tenant: the same answer as every other not-found case.
            metadata = null;
        }

        if (metadata is not null && metadata.ContentType is ArtifactContentTypes.Zip or ArtifactContentTypes.Png or ArtifactContentTypes.Jpeg)
        {
            // A browser trace (credential-bearing, Admin download only) or a screenshot is never a document: the same answer as a missing one, and its bytes are never read (octet-stream stays readable).
            metadata = null;
        }

        if (metadata is null)
        {
            return ReadDocumentOutcome.Refuse(DocumentReadingCodes.DocumentNotFound);
        }

        var limits = _options.ToLimits(maxPages, includeTables);
        if (metadata.SizeBytes > limits.MaxInputBytes)
        {
            _logger.LogWarning("read_document: artifact {ArtifactId} is {Bytes} bytes, over the {Limit} byte cap.", artifactId, metadata.SizeBytes, limits.MaxInputBytes);
            return ReadDocumentOutcome.Refuse(DocumentReadingCodes.DocumentTooLarge);
        }

        byte[] plaintext;
        try
        {
            plaintext = await _reader.ReadPlaintextAsync(metadata, cancellationToken).ConfigureAwait(false);
        }
        catch (ArtifactException ex)
        {
            _logger.LogWarning("read_document: artifact {ArtifactId} could not be read: {Code}.", artifactId, ex.Code);
            return ex.Code == ArtifactErrorCodes.NotFound
                ? ReadDocumentOutcome.Refuse(DocumentReadingCodes.DocumentNotFound)
                : new ReadDocumentOutcome(null, DocumentUnavailableCode, "The document cannot be read right now.", ex.Code == ArtifactErrorCodes.Unavailable ? ReadDocumentFailureKind.Transient : ReadDocumentFailureKind.Failed);
        }

        var extraction = await _extractor.ExtractAsync(plaintext, limits, cancellationToken).ConfigureAwait(false);
        if (!extraction.IsOk)
        {
            _logger.LogWarning("read_document: artifact {ArtifactId} was not read: {Code}.", artifactId, extraction.ErrorCode);
            return extraction.ErrorCode is DocumentReadingCodes.ParseTimeout or DocumentReadingCodes.ParseFailed or DocumentReadingCodes.RuntimeUnavailable
                ? ReadDocumentOutcome.Fail(extraction.ErrorCode, ReadDocumentFailureKind.Failed)
                : ReadDocumentOutcome.Refuse(extraction.ErrorCode!);
        }

        return await ShapeAsync(call, extraction, artifactId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Builds the page records, shapes them and adds the document facts.</summary>
    /// <param name="call">The call.</param>
    /// <param name="extraction">A successful extraction.</param>
    /// <param name="artifactId">The document's artifact id (logging only).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The successful outcome.</returns>
    private async Task<ReadDocumentOutcome> ShapeAsync(ReadDocumentCall call, PdfExtractionResult extraction, Guid artifactId, CancellationToken cancellationToken)
    {
        var needsOcr = !extraction.HasTextLayer && !extraction.Truncated;
        var records = needsOcr
            ? new List<JsonElement>()
            : extraction.Pages.Select(p => JsonSerializer.SerializeToElement(new
            {
                page = p.Page,
                text = p.Text,
                hasText = p.CharCount > 0,
                tables = p.Tables.Select(t => new { rows = t.Rows }),
                charCount = p.CharCount
            })).ToList();

        var shaped = ResultShaper.Shape(records, ResultLimits.HardCap);
        string json;
        if (shaped.IsInline)
        {
            json = shaped.ToToolJson(null, null);
        }
        else
        {
            var written = await _sink.WriteAsync(new ArtifactSinkScope(call.TenantId, call.RunId, call.NodeId, call.ToolVersionId), shaped.ArtifactDocument, shaped.RowCount, cancellationToken).ConfigureAwait(false);
            json = shaped.ToToolJson(written.ArtifactId, written.UnavailableCode);
        }

        var root = JsonNode.Parse(json)!.AsObject();
        root["untrusted"] = true;
        root["document"] = BuildDocumentFacts(extraction, needsOcr, shaped.Truncated);
        _logger.LogInformation(
            "read_document: artifact {ArtifactId} read, status {Status}, {PagesRead} of {PageCount} page(s), stored={Stored}.",
            artifactId, needsOcr ? DocumentReadingCodes.NeedsOcr : DocumentReadingCodes.Ok, extraction.Pages.Count, extraction.PageCount, !shaped.IsInline);
        return new ReadDocumentOutcome(root.ToJsonString(), null, null, ReadDocumentFailureKind.None);
    }

    /// <summary>Builds the document-level facts object.</summary>
    /// <param name="extraction">The extraction.</param>
    /// <param name="needsOcr">True when no page read has a text layer.</param>
    /// <param name="shapedTruncated">The shaper's own truncated flag.</param>
    /// <returns>{status, pageCount, pagesRead, truncated, metadata, message?}.</returns>
    private static JsonObject BuildDocumentFacts(PdfExtractionResult extraction, bool needsOcr, bool shapedTruncated)
    {
        var facts = new JsonObject
        {
            ["status"] = needsOcr ? DocumentReadingCodes.NeedsOcr : DocumentReadingCodes.Ok,
            ["pageCount"] = extraction.PageCount,
            ["pagesRead"] = extraction.Pages.Count,
            ["truncated"] = extraction.Truncated || shapedTruncated,
            ["metadata"] = new JsonObject
            {
                ["title"] = extraction.Metadata.Title,
                ["author"] = extraction.Metadata.Author,
                ["created"] = extraction.Metadata.Created,
                ["producer"] = extraction.Metadata.Producer
            }
        };
        if (needsOcr)
        {
            facts["message"] = DocumentReadingCodes.MessageFor(DocumentReadingCodes.NeedsOcr);
        }

        return facts;
    }

    /// <summary>Parses the arguments strictly.</summary>
    /// <param name="json">The arguments text.</param>
    /// <param name="artifactId">The artifact id.</param>
    /// <param name="maxPages">The caller's maxPages, or null.</param>
    /// <param name="includeTables">The caller's includeTables (true when absent).</param>
    /// <returns>True when the arguments are valid.</returns>
    private static bool TryParseArguments(string json, out Guid artifactId, out int? maxPages, out bool includeTables)
    {
        artifactId = Guid.Empty;
        maxPages = null;
        includeTables = true;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var sawId = false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "artifactId" when property.Value.ValueKind == JsonValueKind.String && Guid.TryParse(property.Value.GetString(), out artifactId) && artifactId != Guid.Empty:
                        sawId = true;
                        break;
                    case "maxPages" when property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var pages) && pages >= 1:
                        maxPages = pages;
                        break;
                    case "includeTables" when property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                        includeTables = property.Value.GetBoolean();
                        break;
                    default:
                        return false;
                }
            }

            return sawId;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
