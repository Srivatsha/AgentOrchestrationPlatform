// File: PdfPigTextExtractor.cs
// The ONE implementation of IPdfTextExtractor, over PdfPig (Apache-2.0, pure managed, no native code). This is the only file that opens a PDF; the library
// types stay inside this project and the result is the plain model of the Application seam.
//
// WHAT THE LIBRARY DOES NOT DO, confirmed for this use: PdfPig only parses and renders content streams to positioned text. It does not run JavaScript or
// actions, does not open embedded files, attachments, links or XFA forms, and does no network access. This adapter never asks it to: no file path or URL
// ever reaches it (the input is a byte buffer), no password is ever tried (a document that needs a password is PDF_ENCRYPTED), and only text, page count and
// four short metadata strings are read.
//
// SAFETY, in the order it applies:
//   1. size cap (DOCUMENT_TOO_LARGE) and the "%PDF-" signature at byte 0 (NOT_A_PDF) are checked BEFORE the parser sees anything;
//   2. a bounded semaphore limits how many parses run at once in the process; waiting for a slot counts against the total deadline;
//   3. the parse runs on a dedicated thread (not the thread pool) with a total and a per-page deadline. PdfPig is synchronous, so the deadline is
//      cooperative: it is checked before every page and before every stream decode (BoundedFilterProvider). The caller stops waiting at the deadline and
//      gets PARSE_TIMEOUT. RESIDUAL RISK: a single page or stream that never returns keeps its thread and its parse slot until it returns; the slot bound
//      keeps the number of such threads at the configured maximum (the platform maximum is 4) and further calls then time out waiting for a slot instead of
//      adding threads. A process restart clears a truly stuck thread;
//   4. decompression bombs: every decoded stream is capped per stream and per document (BoundedFilterProvider); page count, characters per page and in
//      total, tables, rows, cells and cell text are all capped, and a cap that cuts the result sets Truncated;
//   5. invalid input of any kind is INVALID_PDF: no exception text, library message or document value is ever returned or logged (only the exception type
//      name and counts are logged).
// A page that cannot be parsed makes the whole read INVALID_PDF (a silent gap in an invoice is worse than an error).

using System.Diagnostics;
using AgentPlatform.AgentRunner.Application.Documents;
using Microsoft.Extensions.Logging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using UglyToad.PdfPig.Exceptions;

namespace AgentPlatform.AgentRunner.Pdf.PdfPig;

/// <summary>Extracts text, simple tables, page count and metadata from PDF bytes using PdfPig.</summary>
public sealed class PdfPigTextExtractor : IPdfTextExtractor
{
    private const long MaxDecodedStreamBytes = 64L * 1024 * 1024;
    private const long MaxDecodedDocumentBytes = 256L * 1024 * 1024;
    private static readonly byte[] Signature = "%PDF-"u8.ToArray();

    private readonly SemaphoreSlim _slots;
    private readonly ILogger<PdfPigTextExtractor> _logger;
    private readonly Func<ReadOnlyMemory<byte>, PdfExtractionLimits, CancellationToken, PdfExtractionResult> _parse;

    /// <summary>Creates the extractor.</summary>
    /// <param name="maxConcurrentParses">Parses allowed at the same time in this process (already clamped to the platform maximum).</param>
    /// <param name="logger">Logger (codes and counts only).</param>
    public PdfPigTextExtractor(int maxConcurrentParses, ILogger<PdfPigTextExtractor> logger)
        : this(maxConcurrentParses, logger, null)
    {
    }

    /// <summary>Creates the extractor with a replacement parse step (tests use this to inject a slow or stuck parse; production never does).</summary>
    /// <param name="maxConcurrentParses">Parses allowed at the same time.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="parse">The synchronous parse step, or null for the real one.</param>
    internal PdfPigTextExtractor(int maxConcurrentParses, ILogger<PdfPigTextExtractor> logger, Func<ReadOnlyMemory<byte>, PdfExtractionLimits, CancellationToken, PdfExtractionResult>? parse)
    {
        _parse = parse ?? Parse;
        var slots = Math.Clamp(maxConcurrentParses, 1, DocumentReadingLimits.MaxConcurrentParses);
        _slots = new SemaphoreSlim(slots, slots);
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse input over the size cap (DOCUMENT_TOO_LARGE) and input without the "%PDF-" signature at byte 0 (NOT_A_PDF), before any parsing.
    /// 2. Start the total deadline and wait for a parse slot within it; no slot in time is PARSE_TIMEOUT.
    /// 3. Parse on a dedicated thread; the slot is released when that thread ends, not when the caller stops waiting.
    /// 4. Return the parse result, or PARSE_TIMEOUT when the deadline passes first; the caller's own cancellation is rethrown.
    /// </remarks>
    public async Task<PdfExtractionResult> ExtractAsync(ReadOnlyMemory<byte> content, PdfExtractionLimits limits, CancellationToken cancellationToken)
    {
        if (content.Length > limits.MaxInputBytes)
        {
            return PdfExtractionResult.Fail(DocumentReadingCodes.DocumentTooLarge);
        }

        if (content.Length < Signature.Length || !content.Span[..Signature.Length].SequenceEqual(Signature))
        {
            return PdfExtractionResult.Fail(DocumentReadingCodes.NotAPdf);
        }

        // Not disposed on the timeout path: the parse thread may still read its token after the caller has stopped waiting.
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(limits.TotalTimeout);
        var deadline = cts.Token;

        try
        {
            await _slots.WaitAsync(deadline).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _logger.LogWarning("PDF extraction timed out waiting for a parse slot ({Bytes} bytes).", content.Length);
            return PdfExtractionResult.Fail(DocumentReadingCodes.ParseTimeout);
        }

        var work = Task.Factory.StartNew(
            () =>
            {
                try
                {
                    return _parse(content, limits, deadline);
                }
                finally
                {
                    _slots.Release();
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        var finished = await Task.WhenAny(work, Task.Delay(Timeout.Infinite, deadline)).ConfigureAwait(false);
        if (!ReferenceEquals(finished, work))
        {
            cancellationToken.ThrowIfCancellationRequested();
            _logger.LogWarning("PDF extraction passed its deadline ({Bytes} bytes); the caller stopped waiting.", content.Length);
            _ = work.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return PdfExtractionResult.Fail(DocumentReadingCodes.ParseTimeout);
        }

        cts.Dispose();
        return await work.ConfigureAwait(false);
    }

    /// <summary>Parses the document synchronously on the calling (dedicated) thread; never throws.</summary>
    /// <param name="content">The PDF bytes (signature and size already checked).</param>
    /// <param name="limits">The limits.</param>
    /// <param name="deadline">Cancelled when the total time is up.</param>
    /// <returns>The result or a failure with a stable code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Open the document with the bounded filter provider, lenient parsing and no password; an encryption error is PDF_ENCRYPTED, anything else INVALID_PDF.
    /// 2. Read the (capped) metadata, then up to MaxPages pages; before each page check the deadline, after each page the per-page time.
    /// 3. For each page: build words, lines, text and (when asked) tables; cap the text per page and in total.
    /// 4. A decoded-size breach (even one the library swallowed) is DOCUMENT_TOO_LARGE; a deadline is PARSE_TIMEOUT; any other failure is INVALID_PDF.
    /// </remarks>
    private PdfExtractionResult Parse(ReadOnlyMemory<byte> content, PdfExtractionLimits limits, CancellationToken deadline)
    {
        var provider = new BoundedFilterProvider(MaxDecodedStreamBytes, MaxDecodedDocumentBytes, deadline);
        try
        {
            var options = new ParsingOptions
            {
                UseLenientParsing = true,
                SkipMissingFonts = true,
                ClipPaths = false,
                FilterProvider = provider
            };

            using var document = PdfDocument.Open(content, options);
            var pageCount = document.NumberOfPages;
            var metadata = ReadMetadata(document);
            var toRead = Math.Min(pageCount, limits.MaxPages);
            var truncated = pageCount > toRead;
            var pages = new List<PdfPageResult>(Math.Min(toRead, 256));
            var usedChars = 0;

            for (var number = 1; number <= toRead; number++)
            {
                deadline.ThrowIfCancellationRequested();
                if (usedChars >= limits.MaxTotalChars)
                {
                    truncated = true;
                    break;
                }

                var clock = Stopwatch.StartNew();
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
