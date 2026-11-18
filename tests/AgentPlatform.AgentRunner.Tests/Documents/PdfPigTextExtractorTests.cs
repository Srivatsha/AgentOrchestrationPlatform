// File: PdfPigTextExtractorTests.cs
// The REAL PDF reading path against documents written by the independent TestPdfBuilder (bytes the adapter did not produce), with no database and no
// artifact store. The fixture tests run through the REAL WORKER PROCESS (OutOfProcessPdfTextExtractor starting AgentPlatform.AgentRunner.Pdf.Worker), exactly as
// the Runner does; a few rules that need no process (the in-worker extractor's own refusals, the character filter, the options) call PdfPigTextExtractor
// directly. Covered: text, a table found by column alignment, several pages, a scanned (image-only) page, mixed text and scanned
// pages, metadata (short and control-character-stripped), and every failure code (NOT_A_PDF, INVALID_PDF for garbage and for a truncated file,
// DOCUMENT_TOO_LARGE for a file over the cap and for a decompression bomb, PDF_ENCRYPTED, PARSE_TIMEOUT), the page cap with the truncated flag, the
// per-page character cap, the total character cap, the letters cap, WinAnsi characters, a hostile file (JavaScript action, embedded file, launch action and a link to a loopback listener) that is parsed with no
// execution, no file access and no network traffic (with a positive control that the listener would see a connection). The process boundary itself
// (crash, kill, memory, slots, cancellation, contract hygiene) is proved in PdfWorkerIsolationTests.
// No test fixture is committed: every document is generated in memory.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AgentPlatform.AgentRunner.Application.Documents;
using AgentPlatform.AgentRunner.Pdf.PdfPig;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Documents;

/// <summary>Tests of the PDF reading path through the worker process.</summary>
[Collection(PdfWorkerCollection.Name)]
public sealed class PdfPigTextExtractorTests
{
    private static PdfExtractionLimits Limits(int? maxPages = null, bool tables = true) => new DocumentReadingOptions().ToLimits(maxPages, tables);

    private static async Task<PdfExtractionResult> ReadAsync(byte[] bytes, PdfExtractionLimits? limits = null, CancellationToken cancellationToken = default)
    {
        using var extractor = WorkerTestKit.Create();
        return await extractor.ExtractAsync(bytes, limits ?? Limits(), cancellationToken);
    }

    /// <summary>An invoice-like page returns its text in reading order, with the right page count.</summary>
    [Fact]
    public async Task Invoice_ReturnsText()
    {
        var result = await ReadAsync(TestPdfBuilder.Invoice());

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(1, result.PageCount);
        var page = Assert.Single(result.Pages);
        Assert.Contains("Invoice INV-1001 from Acme Supplies Ltd", page.Text, StringComparison.Ordinal);
        Assert.Contains("Total due: 174.99 USD", page.Text, StringComparison.Ordinal);
        Assert.True(page.CharCount > 50);
        Assert.True(result.HasTextLayer);
        Assert.False(result.Truncated);
    }

    /// <summary>Text compressed with Flate is read the same way (the filter provider lets normal streams through).</summary>
    [Fact]
    public async Task CompressedContent_IsRead()
    {
        var result = await ReadAsync(TestPdfBuilder.Invoice(new PdfBuildOptions { Compress = true }));

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Contains("Total due: 174.99 USD", result.Pages[0].Text, StringComparison.Ordinal);
    }

    /// <summary>The aligned columns of the line items are found as one table whose header row and three item rows are cell-accurate; the title and total lines are not in it.</summary>
    [Fact]
    public async Task Invoice_TableIsDetected()
    {
        var result = await ReadAsync(TestPdfBuilder.Invoice());

        var table = Assert.Single(result.Pages[0].Tables);
        Assert.Equal(4, table.Rows.Count);
        Assert.Equal(new[] { "Item", "Qty", "Price" }, table.Rows[0]);
        Assert.Equal(new[] { "Widget", "10", "5.00" }, table.Rows[1]);
        Assert.Equal(new[] { "Gadget", "2", "12.50" }, table.Rows[2]);
        Assert.Equal(new[] { "Gizmo", "1", "99.99" }, table.Rows[3]);
    }

    /// <summary>Tables are skipped when not asked for.</summary>
    [Fact]
    public async Task IncludeTablesFalse_ReturnsNoTables()
    {
        var result = await ReadAsync(TestPdfBuilder.Invoice(), Limits(tables: false));

        Assert.Empty(result.Pages[0].Tables);
        Assert.Contains("Widget", result.Pages[0].Text, StringComparison.Ordinal);
    }

    /// <summary>Several pages come back in order with their own text.</summary>
    [Fact]
    public async Task MultiPage_IsReadInOrder()
    {
        var pages = Enumerable.Range(1, 5).Select(i => TestPdfBuilder.TextPage("Page number " + i + " text")).ToList();

        var result = await ReadAsync(TestPdfBuilder.Build(pages));

        Assert.Equal(5, result.PageCount);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, result.Pages.Select(p => p.Page).ToArray());
        for (var i = 0; i < 5; i++)
        {
            Assert.Contains("Page number " + (i + 1) + " text", result.Pages[i].Text, StringComparison.Ordinal);
        }
    }

    /// <summary>A scanned (image-only) document opens but has no text layer on any page.</summary>
    [Fact]
    public async Task ScannedDocument_HasNoTextLayer()
    {
        var result = await ReadAsync(TestPdfBuilder.Build(new[] { TestPdfBuilder.ScannedPage(), TestPdfBuilder.ScannedPage() }));

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(2, result.PageCount);
        Assert.False(result.HasTextLayer);
        Assert.All(result.Pages, p => Assert.Equal(0, p.CharCount));
    }

    /// <summary>A document with a text page and a scanned page keeps the text and marks the scanned page as having none.</summary>
    [Fact]
    public async Task MixedDocument_FlagsTheImageOnlyPage()
    {
        var result = await ReadAsync(TestPdfBuilder.Build(new[] { TestPdfBuilder.TextPage("Real text here"), TestPdfBuilder.ScannedPage() }));

        Assert.True(result.HasTextLayer);
        Assert.True(result.Pages[0].CharCount > 0);
        Assert.Equal(0, result.Pages[1].CharCount);
    }

    /// <summary>Metadata is returned as short strings with control characters stripped and long values cut.</summary>
    [Fact]
    public async Task Metadata_IsShortAndCleaned()
    {
        var bytes = TestPdfBuilder.Build(
            new[] { TestPdfBuilder.TextPage("hello") },
            new PdfBuildOptions { Title = "Invoice March", Author = "Ann" + new string('x', 400), Producer = "Gen\u0001erator", Created = "D:20260101120000Z" });

        var result = await ReadAsync(bytes);

        Assert.Equal("Invoice March", result.Metadata.Title);
        Assert.Equal(200, result.Metadata.Author!.Length);
        Assert.Equal("Generator", result.Metadata.Producer);
        Assert.Equal("D:20260101120000Z", result.Metadata.Created);
    }

    /// <summary>A file that does not start with the PDF signature is NOT_A_PDF, whatever its name.</summary>
    [Fact]
    public async Task NonPdf_IsNotAPdf()
    {
        var result = await ReadAsync(Encoding.ASCII.GetBytes("<html><body>invoice.pdf</body></html>"));

        Assert.Equal(DocumentReadingCodes.NotAPdf, result.ErrorCode);
    }

    /// <summary>The signature followed by garbage is INVALID_PDF, and the result carries no library text.</summary>
    [Fact]
    public async Task Garbage_IsInvalidPdf()
    {
        var bytes = Encoding.ASCII.GetBytes("%PDF-1.4\n" + new string('Z', 5000));

        var result = await ReadAsync(bytes);

        Assert.Equal(DocumentReadingCodes.InvalidPdf, result.ErrorCode);
        Assert.Empty(result.Pages);
    }

    /// <summary>A valid document cut in the middle is never returned as a clean result: it is INVALID_PDF (or, if the parser recovered it, flagged as read), never an exception.</summary>
    [Fact]
    public async Task TruncatedFile_NeverThrows_AndIsInvalidPdf()
    {
        var full = TestPdfBuilder.Invoice();

        var result = await ReadAsync(full[..(full.Length / 2)]);

        Assert.Equal(DocumentReadingCodes.InvalidPdf, result.ErrorCode);
    }

    /// <summary>A file over the size cap is refused before anything is parsed (generated in memory, 21 MiB).</summary>
    [Fact]
    public async Task HugeFile_IsTooLarge()
    {
        var bytes = new byte[21 * 1024 * 1024];
        Encoding.ASCII.GetBytes("%PDF-1.4\n").CopyTo(bytes, 0);

        var result = await ReadAsync(bytes);

        Assert.Equal(DocumentReadingCodes.DocumentTooLarge, result.ErrorCode);
    }

    /// <summary>A small file that inflates far beyond the per-stream cap is refused as DOCUMENT_TOO_LARGE (the memory side is measured, outside this process, in PdfWorkerIsolationTests; this test asserts no process-global counter).</summary>
    [Fact]
    public async Task DecompressionBomb_IsRefused()
    {
        var bomb = TestPdfBuilder.Bomb(200L * 1024 * 1024);
        Assert.True(bomb.Length < 1024 * 1024, "the bomb itself is small: " + bomb.Length);

        var result = await ReadAsync(bomb);

        Assert.Equal(DocumentReadingCodes.DocumentTooLarge, result.ErrorCode);
        Assert.Empty(result.Pages);
    }

    /// <summary>A content stream that inflates to more than the 4 MiB per-page content budget (still far below the 16 MiB per-stream cap) is refused before a page is built.</summary>
    [Fact]
    public async Task PageContentBudget_RefusesAnOversizedContentStream()
    {
        var result = await ReadAsync(TestPdfBuilder.Bomb(6L * 1024 * 1024));

        Assert.Equal(DocumentReadingCodes.DocumentTooLarge, result.ErrorCode);
    }

    /// <summary>The in-worker extractor, called directly, refuses a size-cap breach and a non-PDF before parsing, never throws on garbage, and honours the caller's cancellation (no process involved).</summary>
    [Fact]
    public async Task InWorkerExtractor_RefusesWithoutParsing_AndNeverThrowsOnGarbage()
    {
        var direct = new PdfPigTextExtractor();

        Assert.Equal(DocumentReadingCodes.NotAPdf, (await direct.ExtractAsync(Encoding.ASCII.GetBytes("<html/>"), Limits(), CancellationToken.None)).ErrorCode);
        Assert.Equal(DocumentReadingCodes.DocumentTooLarge, (await direct.ExtractAsync(TestPdfBuilder.Invoice(), Limits() with { MaxInputBytes = 100 }, CancellationToken.None)).ErrorCode);
        Assert.Equal(DocumentReadingCodes.InvalidPdf, (await direct.ExtractAsync(Encoding.ASCII.GetBytes("%PDF-1.4\n" + new string('Z', 4000)), Limits(), CancellationToken.None)).ErrorCode);
        Assert.True((await direct.ExtractAsync(TestPdfBuilder.Invoice(), Limits(), CancellationToken.None)).IsOk);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => direct.ExtractAsync(TestPdfBuilder.Invoice(), Limits(), cancelled.Token));
    }

    /// <summary>A document that needs a password is PDF_ENCRYPTED and no password is tried.</summary>
    [Fact]
    public async Task PasswordProtected_IsEncrypted()
    {
        var bytes = TestPdfBuilder.Invoice(new PdfBuildOptions { UserPassword = "correct horse" });

        var result = await ReadAsync(bytes);

        Assert.Equal(DocumentReadingCodes.PdfEncrypted, result.ErrorCode);
    }

    /// <summary>A document encrypted only with an owner password (empty user password) opens for anyone, as the PDF standard says, and is read normally.</summary>
    [Fact]
    public async Task OwnerPasswordOnly_IsReadable()
    {
        var bytes = TestPdfBuilder.Invoice(new PdfBuildOptions { UserPassword = string.Empty });

        var result = await ReadAsync(bytes);

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Contains("Total due: 174.99 USD", result.Pages[0].Text, StringComparison.Ordinal);
    }

    /// <summary>The page cap stops reading and flags truncated: 205 pages with the default cap of 200, and a lowered cap of 3.</summary>
    [Fact]
    public async Task PageCap_StopsReading_AndFlagsTruncated()
    {
        var pages = Enumerable.Range(1, 205).Select(i => TestPdfBuilder.TextPage("p" + i)).ToList();
        var bytes = TestPdfBuilder.Build(pages);

        var full = await ReadAsync(bytes);
        var lowered = await ReadAsync(bytes, Limits(maxPages: 3));
        var raisedAttempt = await ReadAsync(bytes, new DocumentReadingOptions { MaxPages = 5000 }.ToLimits(9999, true));

        Assert.Equal(205, full.PageCount);
        Assert.Equal(200, full.Pages.Count);
        Assert.True(full.Truncated);
        Assert.Equal(3, lowered.Pages.Count);
        Assert.True(lowered.Truncated);
        Assert.Equal(200, raisedAttempt.Pages.Count);
    }

    /// <summary>The per-page character cap cuts the text, keeps the true count and sets the truncated flags.</summary>
    [Fact]
    public async Task CharacterCap_CutsText()
    {
        var lines = Enumerable.Range(0, 40).Select(i => new TextItem(72, 760 - (i * 15), "Line number " + i + " of a long page of text")).ToList();
        var limits = new DocumentReadingOptions { MaxCharsPerPage = 100 }.ToLimits(null, true);

        var result = await ReadAsync(TestPdfBuilder.Build(new[] { new PageSpec(lines) }), limits);

        var page = Assert.Single(result.Pages);
        Assert.Equal(100, page.Text.Length);
        Assert.True(page.CharCount > 100);
        Assert.True(page.TextCut);
        Assert.True(result.Truncated);
    }

    /// <summary>Configuration can only lower a limit: a larger value is clamped to the platform maximum, a smaller one is used.</summary>
    [Fact]
    public void Options_OnlyLower()
    {
        var raised = new DocumentReadingOptions { MaxPages = 100000, MaxInputBytes = long.MaxValue, MaxCharsPerPage = int.MaxValue, MaxTotalChars = int.MaxValue, TotalTimeoutSeconds = 9999, PageTimeoutSeconds = 9999, MaxConcurrentParses = 99 };
        var limits = raised.ToLimits(null, true);

        Assert.Equal(DocumentReadingLimits.MaxPages, limits.MaxPages);
        Assert.Equal(DocumentReadingLimits.MaxInputBytes, limits.MaxInputBytes);
        Assert.Equal(DocumentReadingLimits.MaxCharsPerPage, limits.MaxCharsPerPage);
        Assert.Equal(DocumentReadingLimits.MaxTotalChars, limits.MaxTotalChars);
        Assert.Equal(TimeSpan.FromSeconds(DocumentReadingLimits.MaxTotalSeconds), limits.TotalTimeout);
        Assert.Equal(TimeSpan.FromSeconds(DocumentReadingLimits.MaxPageSeconds), limits.PageTimeout);
        Assert.Equal(DocumentReadingLimits.MaxConcurrentParses, raised.EffectiveConcurrency());
        Assert.Equal(DocumentReadingLimits.DefaultConcurrentParses, new DocumentReadingOptions().EffectiveConcurrency());
        Assert.Equal(DocumentReadingLimits.DefaultConcurrentParses, new DocumentReadingOptions { MaxConcurrentParses = 0 }.EffectiveConcurrency());
        Assert.Equal(DocumentReadingLimits.MaxWorkerMemoryMiB * 1024L * 1024L, new DocumentReadingOptions { WorkerMemoryLimitMiB = 999999 }.EffectiveWorkerMemoryBytes());
        Assert.Equal(DocumentReadingLimits.DefaultWorkerMemoryMiB * 1024L * 1024L, new DocumentReadingOptions().EffectiveWorkerMemoryBytes());
        Assert.Equal(512L * 1024 * 1024, new DocumentReadingOptions { WorkerMemoryLimitMiB = 512 }.EffectiveWorkerMemoryBytes());
        Assert.Equal(128L * 1024 * 1024, new DocumentReadingOptions { WorkerMemoryLimitMiB = 1 }.EffectiveWorkerMemoryBytes());
        Assert.Equal(7, new DocumentReadingOptions { MaxPages = 7 }.ToLimits(null, true).MaxPages);
        Assert.Equal(3, new DocumentReadingOptions { MaxPages = 7 }.ToLimits(3, true).MaxPages);
        Assert.Equal(DocumentReadingLimits.MaxPages, new DocumentReadingOptions { MaxPages = 0 }.ToLimits(null, true).MaxPages);
    }

    /// <summary>A parse that cannot finish inside its deadline returns PARSE_TIMEOUT (a 1 ms deadline over a 200-page document: the worker is killed or stops itself).</summary>
    [Fact]
    public async Task TightDeadline_IsParseTimeout()
    {
        var pages = Enumerable.Range(1, 200).Select(i => TestPdfBuilder.TextPage("page " + i)).ToList();
        var limits = Limits() with { TotalTimeout = TimeSpan.FromMilliseconds(1) };

        var result = await ReadAsync(TestPdfBuilder.Build(pages), limits);

        Assert.Equal(DocumentReadingCodes.ParseTimeout, result.ErrorCode);
    }

    /// <summary>The caller's own cancellation is not turned into a PARSE_TIMEOUT answer.</summary>
    [Fact]
    public async Task CallerCancellation_IsRethrown()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReadAsync(TestPdfBuilder.Invoice(), Limits(), cts.Token));
    }

    /// <summary>
    /// A hostile document (JavaScript open action, an embedded file whose name is a path, a launch action and a link to a loopback listener) is parsed as plain
    /// content: the text is read, no file is created, and no connection reaches the listener. This guards FILE and NETWORK side effects only (it does not prove
    /// anything about CPU or memory use). A positive control first: one deliberate client connection must be counted, so a listener that could not see a
    /// connection would fail the test instead of passing it.
    /// </summary>
    [Fact]
    public async Task HostileContent_IsParsedWithoutExecutionFileAccessOrNetwork()
    {
        var marker = Path.Combine(Path.GetTempPath(), "pdf-hostile-" + Guid.NewGuid().ToString("N") + ".txt");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var connections = 0;
        var accept = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    Interlocked.Increment(ref connections);
                }
            }
            catch (Exception)
            {
                // the listener was stopped
            }
        });

        using (var control = new TcpClient())
        {
            await control.ConnectAsync(IPAddress.Loopback, port);
            await WaitForAsync(() => Volatile.Read(ref connections) == 1, "the listener did not see the positive-control connection");
        }

        Assert.Equal(1, Volatile.Read(ref connections));
        Interlocked.Exchange(ref connections, 0);

        var escapedMarker = marker.Replace("\\", "\\\\", StringComparison.Ordinal);
        var extra = new Dictionary<int, (string, byte[]?)>
        {
            [100] = ($"<< /Type /Filespec /F ({escapedMarker}) /UF ({escapedMarker}) /EF << /F 101 0 R >> >>", null),
            [101] = ("<< /Type /EmbeddedFile /Params << /Size 12 >> >>", Encoding.ASCII.GetBytes("MZ-not-opened")),
            [102] = ($"<< /Type /Annot /Subtype /Link /Rect [72 700 300 720] /A << /S /URI /URI (http://127.0.0.1:{port}/beacon) >> >>", null),
            [103] = ($"<< /Type /Annot /Subtype /Link /Rect [72 650 300 670] /A << /S /Launch /F ({escapedMarker}) >> >>", null),
        };
        var options = new PdfBuildOptions
        {
            CatalogExtra = $"/OpenAction << /S /JavaScript /JS (this.exportDataObject\\({{cName:\\\"x\\\"}}\\); app.launchURL\\(\\\"http://127.0.0.1:{port}/js\\\"\\);) >> /Names << /EmbeddedFiles << /Names [ (evil.txt) 100 0 R ] >> >> /AA << /WC << /S /JavaScript /JS (app.alert\\(1\\)) >> >>",
            FirstPageExtra = "/Annots [102 0 R 103 0 R] /AA << /O << /S /JavaScript /JS (app.alert\\(2\\)) >> >>",
            ExtraObjects = extra,
        };

        var result = await ReadAsync(TestPdfBuilder.Build(new[] { TestPdfBuilder.TextPage("Harmless visible text") }, options));
        listener.Stop();
        await accept;

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Contains("Harmless visible text", result.Pages[0].Text, StringComparison.Ordinal);
        Assert.False(File.Exists(marker), "the embedded file or launch target was touched");
        Assert.Equal(0, Volatile.Read(ref connections));
    }

    private static async Task WaitForAsync(Func<bool> condition, string failure)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), failure);
            await Task.Delay(10);
        }
    }

    // ---- caps: total characters, letters, WinAnsi ----

    /// <summary>The total character cap stops reading after the page that reaches it, keeps the earlier pages and sets truncated.</summary>
    [Fact]
    public async Task TotalCharacterCap_StopsReading_AndFlagsTruncated()
    {
        var pages = Enumerable.Range(1, 6).Select(i => TestPdfBuilder.TextPage("Page " + i + " " + new string('x', 60))).ToList();
        var limits = new DocumentReadingOptions { MaxTotalChars = 150 }.ToLimits(null, true);

        var result = await ReadAsync(TestPdfBuilder.Build(pages), limits);

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(6, result.PageCount);
        Assert.True(result.Truncated);
        Assert.InRange(result.Pages.Count, 2, 3);
        Assert.True(result.Pages.Sum(p => p.Text.Length) <= 150);
        Assert.True(result.Pages[^1].TextCut || result.Pages.Count < 6);
    }

    /// <summary>A page with more letters than the per-page cap takes the letters-capped path: only the first letters are laid out, the text is cut, the count says "more than the cap", and the result is truncated.</summary>
    [Fact]
    public async Task LettersCap_IsHit_ByAPageWithMoreLettersThanTheCap()
    {
        var limits = new DocumentReadingOptions { MaxCharsPerPage = 50 }.ToLimits(null, true);
        var page = new PageSpec(new[] { new TextItem(72, 700, new string('q', 400)) });

        var result = await ReadAsync(TestPdfBuilder.Build(new[] { page }), limits);

        var read = Assert.Single(result.Pages);
        Assert.True(read.TextCut);
        Assert.Equal(50, read.Text.Length);
        Assert.Equal(51, read.CharCount);
        Assert.True(result.Truncated);
    }

    /// <summary>WinAnsi characters (an accented letter and the euro sign) written by the builder come back as the right Unicode characters.</summary>
    [Fact]
    public async Task WinAnsiCharacters_AreDecoded()
    {
        var result = await ReadAsync(TestPdfBuilder.Build(new[] { TestPdfBuilder.TextPage("Café Crème 12€") }));

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Contains("Café Crème 12€", result.Pages[0].Text, StringComparison.Ordinal);
    }

    /// <summary>NEEDS_OCR logic at the extractor: a document that opens with no text on the pages read, when the page cap hid the rest, is flagged truncated (the runtime must then not call it a scan).</summary>
    [Fact]
    public async Task ScannedPagesThenText_WithTheCapHidingTheText_IsTruncatedWithNoTextLayer()
    {
        var pages = Enumerable.Range(1, 200).Select(_ => TestPdfBuilder.ScannedPage()).Append(TestPdfBuilder.TextPage("Invoice total 5")).ToList();

        var result = await ReadAsync(TestPdfBuilder.Build(pages));

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(201, result.PageCount);
        Assert.Equal(200, result.Pages.Count);
        Assert.False(result.HasTextLayer);
        Assert.True(result.Truncated);
    }

    /// <summary>The metadata cleaner strips control characters and cuts long values.</summary>
    [Fact]
    public void Clean_StripsControlCharacters()
    {
        Assert.Equal("ab", PdfPigTextExtractor.Clean("a\u0000b\u0007"));
        Assert.Null(PdfPigTextExtractor.Clean("   "));
        Assert.Null(PdfPigTextExtractor.Clean("\u0001\u0002"));
        Assert.Equal(200, PdfPigTextExtractor.Clean(new string('q', 500))!.Length);
    }
}
