// File: PdfTextExtraction.cs
// The adapter seam of the "read document" operation (build-pdf-document-reading). The Runner reads PDF bytes through the artifact store and hands
// them to ONE IPdfTextExtractor; the only implementation lives in AgentPlatform.AgentRunner.Pdf.PdfPig, the only project that references the PDF library.
// NO PDF library type crosses this seam: the input is bytes plus a limits record, the output is the plain models below, so the library can be replaced
// by writing one adapter. The seam carries stable error CODES only (never an exception text or a library message), and the extractor must never throw
// for hostile or corrupt input: it returns a result with an error code.
//
// PROCESS ISOLATION: in the Runner the seam is implemented by a client (OutOfProcessPdfTextExtractor) that parses in a separate WORKER PROCESS, because a
// hostile PDF can crash (stack overflow), spin or exhaust memory in a parser and none of that can be stopped inside the Runner's own process. The worker's
// verdict crosses the process boundary only as the plain models below plus fixed codes, never as library text.
//
// Platform maxima (DocumentReadingLimits) are constants; configuration (DocumentReadingOptions) can only LOWER them, never raise them.

namespace AgentPlatform.AgentRunner.Application.Documents;

/// <summary>The stable codes of the read_document operation. Fixed text for each lives in <see cref="DocumentReadingCodes.MessageFor"/>.</summary>
public static class DocumentReadingCodes
{
    /// <summary>Not found: no readable artifact of this run (the identical answer for every cause).</summary>
    public const string DocumentNotFound = "DOCUMENT_NOT_FOUND";

    /// <summary>Status (not an error): the document opened but no page has a text layer.</summary>
    public const string NeedsOcr = "NEEDS_OCR";

    /// <summary>Status: the document was read.</summary>
    public const string Ok = "OK";

    /// <summary>The bytes do not start with the PDF signature.</summary>
    public const string NotAPdf = "NOT_A_PDF";

    /// <summary>The bytes start like a PDF but could not be parsed.</summary>
    public const string InvalidPdf = "INVALID_PDF";

    /// <summary>The document needs a password; none is ever tried.</summary>
    public const string PdfEncrypted = "PDF_ENCRYPTED";

    /// <summary>The document is larger than the input size cap.</summary>
    public const string DocumentTooLarge = "DOCUMENT_TOO_LARGE";

    /// <summary>The parse did not finish within its deadline (or no parse slot became free in time).</summary>
    public const string ParseTimeout = "PARSE_TIMEOUT";

    /// <summary>The parser process crashed, was killed by its memory or process limit, or returned an unusable answer. Not retried: the same file will fail again.</summary>
    public const string ParseFailed = "PARSE_FAILED";

    /// <summary>The PDF parser process cannot be started on this host (worker missing or not startable). An operator problem, not a document problem.</summary>
    public const string RuntimeUnavailable = "DOCUMENT_RUNTIME_UNAVAILABLE";

    /// <summary>Returns the fixed, model-safe sentence for a code (never carries a value from the document).</summary>
    /// <param name="code">One of the codes above.</param>
    /// <returns>The sentence.</returns>
    public static string MessageFor(string code) => code switch
    {
        DocumentNotFound => "No such document.",
        NeedsOcr => "This PDF has no text layer (it looks scanned), so no text could be read. It needs OCR, which is not available yet.",
        NotAPdf => "The document is not a PDF file.",
        InvalidPdf => "The PDF could not be read because it is damaged or not valid.",
        PdfEncrypted => "The PDF is password protected, so it cannot be read.",
        DocumentTooLarge => "The PDF is larger than the size this platform will read.",
        ParseTimeout => "Reading the PDF took too long and was stopped.",
        ParseFailed => "The PDF could not be read safely and was stopped. It may be damaged or unusually complex.",
        RuntimeUnavailable => "Reading PDFs is not available on this host right now.",
        _ => "The document could not be read."
    };
}

/// <summary>Platform maxima for reading one document. Configuration may lower every value, never raise it.</summary>
public static class DocumentReadingLimits
{
    /// <summary>Input size, in bytes (20 MiB). Also bounded by the artifact store's own 16 MiB per-artifact limit.</summary>
    public const long MaxInputBytes = 20L * 1024 * 1024;

    /// <summary>Pages read at most.</summary>
    public const int MaxPages = 200;

    /// <summary>Characters of text kept per page at most.</summary>
    public const int MaxCharsPerPage = 100_000;

    /// <summary>Characters of text kept in total at most.</summary>
    public const int MaxTotalChars = 2_000_000;

    /// <summary>Wall-clock seconds for the whole parse at most.</summary>
    public const int MaxTotalSeconds = 20;

    /// <summary>Wall-clock seconds for one page at most.</summary>
    public const int MaxPageSeconds = 5;

    /// <summary>Parser worker processes alive at the same time in one Runner at most.</summary>
    public const int MaxConcurrentParses = 4;

    /// <summary>Parser worker processes alive at the same time by default.</summary>
    public const int DefaultConcurrentParses = 2;

    /// <summary>Memory limit of one parser worker process in MiB at most (enforced by a Windows Job object; see the adapter).</summary>
    public const int MaxWorkerMemoryMiB = 2048;

    /// <summary>Memory limit of one parser worker process in MiB by default.</summary>
    public const int DefaultWorkerMemoryMiB = 1024;

    /// <summary>Tables kept per page at most.</summary>
    public const int MaxTablesPerPage = 20;

    /// <summary>Rows kept per table at most.</summary>
    public const int MaxRowsPerTable = 200;

    /// <summary>Cells kept per row at most.</summary>
    public const int MaxCellsPerRow = 30;

    /// <summary>Characters kept per table cell at most.</summary>
    public const int MaxCellChars = 500;

    /// <summary>Characters kept per metadata value at most.</summary>
    public const int MaxMetadataChars = 200;
}

/// <summary>The limits of one extraction, already clamped to the platform maxima.</summary>
/// <param name="MaxInputBytes">Input size cap.</param>
/// <param name="MaxPages">Pages to read; reading stops there and the result is flagged truncated.</param>
/// <param name="MaxCharsPerPage">Text characters kept per page.</param>
/// <param name="MaxTotalChars">Text characters kept in total.</param>
/// <param name="TotalTimeout">Deadline for the whole parse (queueing for a parse slot included).</param>
/// <param name="PageTimeout">Deadline for one page.</param>
/// <param name="IncludeTables">Whether to run the table heuristic.</param>
/// <param name="MaxTablesPerPage">Tables kept per page.</param>
/// <param name="MaxRowsPerTable">Rows kept per table.</param>
/// <param name="MaxCellsPerRow">Cells kept per row.</param>
/// <param name="MaxCellChars">Characters kept per cell.</param>
public sealed record PdfExtractionLimits(
    long MaxInputBytes,
    int MaxPages,
    int MaxCharsPerPage,
    int MaxTotalChars,
    TimeSpan TotalTimeout,
    TimeSpan PageTimeout,
    bool IncludeTables,
    int MaxTablesPerPage,
    int MaxRowsPerTable,
    int MaxCellsPerRow,
    int MaxCellChars);

/// <summary>One detected table: rows of cell text.</summary>
/// <param name="Rows">The rows, top to bottom; each row is its cells, left to right.</param>
public sealed record PdfTable(IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>One page of extracted content.</summary>
/// <param name="Page">The 1-based page number.</param>
/// <param name="Text">The page text (cut to the per-page and total caps).</param>
/// <param name="Tables">Tables detected on the page (empty when none, or when tables were not asked for).</param>
/// <param name="CharCount">Characters of text found on the page before any cap (0 for an image-only page).</param>
/// <param name="TextCut">True when <paramref name="Text"/> was cut by a character cap.</param>
public sealed record PdfPageResult(int Page, string Text, IReadOnlyList<PdfTable> Tables, int CharCount, bool TextCut);

/// <summary>Document metadata: short, control-character-stripped strings only; null when absent.</summary>
/// <param name="Title">Title.</param>
/// <param name="Author">Author.</param>
/// <param name="Created">Creation date, as the document states it (text).</param>
/// <param name="Producer">Producer.</param>
public sealed record PdfMetadata(string? Title, string? Author, string? Created, string? Producer)
{
    /// <summary>No metadata.</summary>
    public static readonly PdfMetadata Empty = new(null, null, null, null);
}

/// <summary>The result of one extraction.</summary>
/// <param name="ErrorCode">A <see cref="DocumentReadingCodes"/> failure code, or null when the document was read (even with no text).</param>
/// <param name="PageCount">Pages the document declares (0 on failure).</param>
/// <param name="Pages">The pages read, in order; at most the page cap.</param>
/// <param name="Metadata">The metadata.</param>
/// <param name="Truncated">True when the page cap or a character cap cut the result.</param>
public sealed record PdfExtractionResult(string? ErrorCode, int PageCount, IReadOnlyList<PdfPageResult> Pages, PdfMetadata Metadata, bool Truncated)
{
    /// <summary>True when the document opened.</summary>
    public bool IsOk => ErrorCode is null;

    /// <summary>True when at least one page read has text.</summary>
    public bool HasTextLayer => Pages.Any(p => p.CharCount > 0);

    /// <summary>Builds a failure.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The failure result.</returns>
    public static PdfExtractionResult Fail(string code) => new(code, 0, Array.Empty<PdfPageResult>(), PdfMetadata.Empty, false);
}

/// <summary>Extracts text, simple tables, page count and metadata from PDF bytes. Never throws for bad input; never sees a path or a URL.</summary>
public interface IPdfTextExtractor
{
    /// <summary>Extracts one document.</summary>
    /// <param name="content">The PDF bytes (read from the artifact store).</param>
    /// <param name="limits">The limits to apply (already clamped to the platform maxima).</param>
    /// <param name="cancellationToken">Cancellation of the caller.</param>
    /// <returns>The result, or a failure with a stable code.</returns>
    Task<PdfExtractionResult> ExtractAsync(ReadOnlyMemory<byte> content, PdfExtractionLimits limits, CancellationToken cancellationToken);
}

/// <summary>Configuration of document reading (section "DocumentReading"). Every value can only LOWER the platform maximum.</summary>
public sealed class DocumentReadingOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "DocumentReading";

    /// <summary>Input size cap in bytes.</summary>
    public long MaxInputBytes { get; set; } = DocumentReadingLimits.MaxInputBytes;

    /// <summary>Pages read at most.</summary>
    public int MaxPages { get; set; } = DocumentReadingLimits.MaxPages;

    /// <summary>Characters kept per page.</summary>
    public int MaxCharsPerPage { get; set; } = DocumentReadingLimits.MaxCharsPerPage;

    /// <summary>Characters kept in total.</summary>
    public int MaxTotalChars { get; set; } = DocumentReadingLimits.MaxTotalChars;

    /// <summary>Whole-parse deadline in seconds.</summary>
    public int TotalTimeoutSeconds { get; set; } = DocumentReadingLimits.MaxTotalSeconds;

    /// <summary>Per-page deadline in seconds.</summary>
    public int PageTimeoutSeconds { get; set; } = DocumentReadingLimits.MaxPageSeconds;

    /// <summary>Parser worker processes at the same time (default 2, platform maximum 4).</summary>
    public int MaxConcurrentParses { get; set; } = DocumentReadingLimits.DefaultConcurrentParses;

    /// <summary>Memory limit of one parser worker process in MiB (default 1024, platform maximum 2048; lowered only).</summary>
    public int WorkerMemoryLimitMiB { get; set; } = DocumentReadingLimits.DefaultWorkerMemoryMiB;

    /// <summary>Builds the clamped limits of one call.</summary>
    /// <param name="requestedMaxPages">The tool call's maxPages (lowered only), or null.</param>
    /// <param name="includeTables">The tool call's includeTables.</param>
    /// <returns>Limits with every value between 1 and the platform maximum.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Clamp each configured value into 1..platform maximum (a missing, zero or negative value becomes the maximum; a larger one is lowered).
    /// 2. Lower MaxPages further to the call's maxPages when given (never raise it).
    /// </remarks>
    public PdfExtractionLimits ToLimits(int? requestedMaxPages, bool includeTables)
    {
        var pages = Clamp(MaxPages, DocumentReadingLimits.MaxPages);
        if (requestedMaxPages is { } requested && requested >= 1)
        {
            pages = Math.Min(pages, requested);
        }

        return new PdfExtractionLimits(
            ClampLong(MaxInputBytes, DocumentReadingLimits.MaxInputBytes),
            pages,
            Clamp(MaxCharsPerPage, DocumentReadingLimits.MaxCharsPerPage),
            Clamp(MaxTotalChars, DocumentReadingLimits.MaxTotalChars),
            TimeSpan.FromSeconds(Clamp(TotalTimeoutSeconds, DocumentReadingLimits.MaxTotalSeconds)),
            TimeSpan.FromSeconds(Clamp(PageTimeoutSeconds, DocumentReadingLimits.MaxPageSeconds)),
            includeTables,
            DocumentReadingLimits.MaxTablesPerPage,
            DocumentReadingLimits.MaxRowsPerTable,
            DocumentReadingLimits.MaxCellsPerRow,
            DocumentReadingLimits.MaxCellChars);
    }

    /// <summary>Gets the worker memory limit in bytes, clamped to 128 MiB..platform maximum (a missing or non-positive value is the default).</summary>
    /// <returns>The limit in bytes.</returns>
    public long EffectiveWorkerMemoryBytes()
    {
        var mib = WorkerMemoryLimitMiB < 1 ? DocumentReadingLimits.DefaultWorkerMemoryMiB : WorkerMemoryLimitMiB;
        return Math.Clamp(mib, 128, DocumentReadingLimits.MaxWorkerMemoryMiB) * 1024L * 1024L;
    }

    /// <summary>Gets the parallel-parse bound, clamped to 1..platform maximum.</summary>
    /// <returns>The bound.</returns>
    public int EffectiveConcurrency() =>
        MaxConcurrentParses < 1 ? DocumentReadingLimits.DefaultConcurrentParses : Math.Min(MaxConcurrentParses, DocumentReadingLimits.MaxConcurrentParses);

    private static int Clamp(int value, int max) => value < 1 ? max : Math.Min(value, max);

    private static long ClampLong(long value, long max) => value < 1 ? max : Math.Min(value, max);
}
