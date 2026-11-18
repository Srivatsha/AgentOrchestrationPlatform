// File: PdfPigTextExtractor.cs
// The IN-WORKER implementation of IPdfTextExtractor, over PdfPig (Apache-2.0, pure managed, no native code). It is the only file that opens a PDF. The Runner
// never calls it directly in production: the Runner's extractor is OutOfProcessPdfTextExtractor, which runs THIS class inside a separate worker process
// (AgentPlatform.AgentRunner.Pdf.Worker, through PdfWorkerHost). It stays directly callable so the parsing rules can be tested in one process.
//
// WHAT THE LIBRARY DOES NOT DO, confirmed for this use: PdfPig only parses and renders content streams to positioned text. It does not run JavaScript or
// actions, does not open embedded files, attachments, links or XFA forms, and does no network access. This class never asks it to: no file path or URL
// ever reaches it (the input is a byte buffer), no password is ever tried (a document that needs a password is PDF_ENCRYPTED), and only text, page count and
// four short metadata strings are read.
//
// WHY A SEPARATE PROCESS: PdfPig is synchronous and recursive. A hostile file can overflow the stack (a deep page tree or reference chain: no exception can
// catch that, the process dies), spin the CPU in many tiny text operations (a thread cannot be killed), or make the library allocate gigabytes before any
// cap can act. None of that can be contained inside the Runner. So the parse runs in a worker process that the Runner can kill, that has a memory limit and
// that has no secrets; a crash there is the code PARSE_FAILED, not a crashed Runner.
//
// SAFETY INSIDE THE WORKER, in the order it applies (defence in depth, none of it is the outer guard):
//   1. size cap (DOCUMENT_TOO_LARGE) and the "%PDF-" signature at byte 0 (NOT_A_PDF) are checked BEFORE the parser sees anything;
//   2. the parse is synchronous on the calling thread with a cooperative deadline: it is checked before every page and before every stream decode
//      (BoundedFilterProvider). It cannot interrupt the library inside one page; the worker process kill at the total deadline is the real time guard;
//   3. PdfPig's own MaxStackDepth is set low (50). It does NOT stop stack overflow from the page tree or reference chains (the library recurses outside its
//      counter); the process boundary is the guard for that;
//   4. decompression bombs: decoded streams are capped per stream (16 MiB), per document (64 MiB) and per page of content (4 MiB) BEFORE the decode where
//      the filter allows (BoundedFilterProvider); page count, characters per page and in total, tables, rows, cells and cell text are all capped, and a cap
//      that cuts the result sets Truncated;
//   5. all text is filtered for invisible and control characters (TextSanitizer);
//   6. invalid input of any kind is INVALID_PDF: no exception text, library message or document value is ever returned or logged (only the exception type
//      name and counts are logged).
// A page that cannot be parsed makes the whole read INVALID_PDF (a silent gap in an invoice is worse than an error).
// RESIDUAL RISKS: one page can still make the library allocate a lot (a content stream within its 4 MiB budget holding one huge string builds a letter object
// per character before any cap sees it); that is bounded by the worker's memory limit and deadline. The per-page timeout is checked only after a page has
// finished, so it cannot cut a page that never returns.

using System.Diagnostics;
using AgentPlatform.AgentRunner.Application.Documents;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using UglyToad.PdfPig.Exceptions;

namespace AgentPlatform.AgentRunner.Pdf.PdfPig;

/// <summary>Extracts text, simple tables, page count and metadata from PDF bytes using PdfPig (run inside the worker process).</summary>
public sealed class PdfPigTextExtractor : IPdfTextExtractor
{
    /// <summary>PdfPig's own recursion counter, set low. It does not prevent a stack overflow (see the file header).</summary>
    internal const int ParserMaxStackDepth = 50;

    private static readonly byte[] Signature = "%PDF-"u8.ToArray();

    private readonly ILogger _logger;

    /// <summary>Creates the extractor.</summary>
    /// <param name="logger">Logger (codes and counts only), or null for none (the worker process has no logging).</param>
    public PdfPigTextExtractor(ILogger<PdfPigTextExtractor>? logger = null)
    {
        _logger = logger ?? NullLogger<PdfPigTextExtractor>.Instance;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse input over the size cap (DOCUMENT_TOO_LARGE) and input without the "%PDF-" signature at byte 0 (NOT_A_PDF), before any parsing.
    /// 2. Start the total deadline (cooperative: see the file header) and parse synchronously on the calling thread.
    /// 3. Return the parse result; the caller's own cancellation is rethrown, a passed deadline is PARSE_TIMEOUT.
    /// </remarks>
    public Task<PdfExtractionResult> ExtractAsync(ReadOnlyMemory<byte> content, PdfExtractionLimits limits, CancellationToken cancellationToken)
    {
        if (content.Length > limits.MaxInputBytes)
        {
            return Task.FromResult(PdfExtractionResult.Fail(DocumentReadingCodes.DocumentTooLarge));
        }

        if (content.Length < Signature.Length || !content.Span[..Signature.Length].SequenceEqual(Signature))
        {
            return Task.FromResult(PdfExtractionResult.Fail(DocumentReadingCodes.NotAPdf));
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(limits.TotalTimeout);
        var result = Parse(content, limits, cts.Token);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(result);
    }

    /// <summary>Parses the document synchronously on the calling thread; never throws.</summary>
    /// <param name="content">The PDF bytes (signature and size already checked).</param>
    /// <param name="limits">The limits.</param>
    /// <param name="deadline">Cancelled when the total time is up.</param>
    /// <returns>The result or a failure with a stable code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Open the document with the bounded filter provider, lenient parsing, a low MaxStackDepth and no password; an encryption error is PDF_ENCRYPTED,
    ///    anything else INVALID_PDF.
    /// 2. Read the (capped) metadata, then up to MaxPages pages; before each page check the deadline and reset the page content budget, after each page the
    ///    per-page time (a check made AFTER the page finished: it cannot interrupt a page that never returns; the worker kill is the guard for that).
    /// 3. For each page: build words, lines, text and (when asked) tables; cap the text per page and in total, and the table text in total.
    /// 4. A decoded-size breach (even one the library swallowed) is DOCUMENT_TOO_LARGE; an out-of-memory condition is DOCUMENT_TOO_LARGE; a deadline is
    ///    PARSE_TIMEOUT; any other failure is INVALID_PDF.
    /// </remarks>
    private PdfExtractionResult Parse(ReadOnlyMemory<byte> content, PdfExtractionLimits limits, CancellationToken deadline)
    {
        var provider = new BoundedFilterProvider(
            BoundedFilterProvider.DefaultMaxStreamBytes, BoundedFilterProvider.DefaultMaxDocumentBytes, BoundedFilterProvider.DefaultMaxPageContentBytes, deadline);
        try
        {
            var options = new ParsingOptions
            {
                UseLenientParsing = true,
                SkipMissingFonts = true,
                ClipPaths = false,
                MaxStackDepth = ParserMaxStackDepth,
                FilterProvider = provider
            };

            using var document = PdfDocument.Open(content, options);
            var pageCount = document.NumberOfPages;
            var metadata = ReadMetadata(document);
            var toRead = Math.Min(pageCount, limits.MaxPages);
            var truncated = pageCount > toRead;
            var pages = new List<PdfPageResult>(Math.Min(toRead, 256));
            var usedChars = 0;
            var usedTableChars = 0;

            for (var number = 1; number <= toRead; number++)
            {
                deadline.ThrowIfCancellationRequested();
                if (usedChars >= limits.MaxTotalChars)
                {
                    truncated = true;
                    break;
                }

                var clock = Stopwatch.StartNew();
                provider.BeginPage();
                var page = document.GetPage(number);
                var letters = page.Letters;
                var letterCap = limits.MaxCharsPerPage + 1;
                var lettersCapped = letters.Count > letterCap;
                var words = NearestNeighbourWordExtractor.Instance
                    .GetWords(lettersCapped ? letters.Take(letterCap).ToList() : letters)
                    .Select(w => new WordBox(w.Text, w.BoundingBox.Left, w.BoundingBox.Right, (w.BoundingBox.Bottom + w.BoundingBox.Top) / 2.0, w.BoundingBox.Top - w.BoundingBox.Bottom));
                var lines = PdfLayoutAnalyzer.BuildLines(words);
                var text = PdfLayoutAnalyzer.RenderText(lines);
                var tables = limits.IncludeTables ? PdfLayoutAnalyzer.DetectTables(lines, limits) : Array.Empty<PdfTable>();
                var tableChars = tables.Sum(t => t.Rows.Sum(r => r.Sum(c => c.Length)));
                if (usedTableChars + tableChars > limits.MaxTotalChars)
                {
                    tables = Array.Empty<PdfTable>();
                    tableChars = 0;
                    truncated = true;
                }

                usedTableChars += tableChars;

                var charCount = lettersCapped ? Math.Max(text.Length, letterCap) : text.Length;
                var room = Math.Min(limits.MaxCharsPerPage, limits.MaxTotalChars - usedChars);
                var cut = text.Length > room;
                if (cut)
                {
                    text = text[..room];
                    truncated = true;
                }

                usedChars += text.Length;
                pages.Add(new PdfPageResult(number, text, tables, string.IsNullOrWhiteSpace(text) && !cut ? 0 : charCount, cut || lettersCapped));
                if (lettersCapped)
                {
                    truncated = true;
                }

                if (clock.Elapsed > limits.PageTimeout)
                {
                    return PdfExtractionResult.Fail(DocumentReadingCodes.ParseTimeout);
                }
            }

            if (provider.Exceeded)
            {
                return PdfExtractionResult.Fail(DocumentReadingCodes.DocumentTooLarge);
            }

            deadline.ThrowIfCancellationRequested();
            _logger.LogInformation("PDF extraction read {Pages} of {PageCount} page(s), {Chars} character(s), truncated={Truncated}.", pages.Count, pageCount, usedChars, truncated);
            return new PdfExtractionResult(null, pageCount, pages, metadata, truncated);
        }
        catch (OutOfMemoryException)
        {
            return PdfExtractionResult.Fail(DocumentReadingCodes.DocumentTooLarge);
        }
        catch (Exception ex)
        {
            var code = Classify(ex, provider, deadline);
            _logger.LogWarning("PDF extraction failed with {Code} ({ExceptionType}).", code, ex.GetType().Name);
            return PdfExtractionResult.Fail(code);
        }
    }

    /// <summary>Maps a parse exception to a stable code, looking through wrapped exceptions.</summary>
    /// <param name="exception">The exception.</param>
    /// <param name="provider">The document's filter provider (its Exceeded flag survives a swallowed or wrapped breach).</param>
    /// <param name="deadline">The deadline token.</param>
    /// <returns>PDF_ENCRYPTED, DOCUMENT_TOO_LARGE, PARSE_TIMEOUT or INVALID_PDF.</returns>
    private static string Classify(Exception exception, BoundedFilterProvider provider, CancellationToken deadline)
    {
        if (provider.Exceeded)
        {
            return DocumentReadingCodes.DocumentTooLarge;
        }

        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is PdfDocumentEncryptedException)
            {
                return DocumentReadingCodes.PdfEncrypted;
            }

            if (current is OperationCanceledException || deadline.IsCancellationRequested)
            {
                return DocumentReadingCodes.ParseTimeout;
            }
        }

        return DocumentReadingCodes.InvalidPdf;
    }

    /// <summary>Reads the four metadata values as short, control-character-stripped strings.</summary>
    /// <param name="document">The open document.</param>
    /// <returns>The metadata; a value that cannot be read is null.</returns>
    private static PdfMetadata ReadMetadata(PdfDocument document)
    {
        try
        {
            var info = document.Information;
            return new PdfMetadata(Clean(info.Title), Clean(info.Author), Clean(info.CreationDate), Clean(info.Producer));
        }
        catch (Exception)
        {
            return PdfMetadata.Empty;
        }
    }

    /// <summary>Strips control characters and cuts a metadata value to its cap.</summary>
    /// <param name="value">The raw value.</param>
    /// <returns>The cleaned value, or null when nothing is left.</returns>
    internal static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var kept = new string(value.Where(c => !char.IsControl(c) && !char.IsSurrogate(c) && char.GetUnicodeCategory(c) is not (System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator or System.Globalization.UnicodeCategory.Format)).ToArray()).Trim();
        if (kept.Length > DocumentReadingLimits.MaxMetadataChars)
        {
            kept = kept[..DocumentReadingLimits.MaxMetadataChars];
        }

        return kept.Length == 0 ? null : kept;
    }
}
