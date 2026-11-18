// File: PdfPigTextExtractorTests.cs
// The REAL PdfPig adapter (PdfPigTextExtractor) against documents written by the independent TestPdfBuilder (bytes the adapter did not produce), with no
// database and no artifact store. Covered: text, a table found by column alignment, several pages, a scanned (image-only) page, mixed text and scanned
// pages, metadata (short and control-character-stripped), and every failure code (NOT_A_PDF, INVALID_PDF for garbage and for a truncated file,
// DOCUMENT_TOO_LARGE for a file over the cap and for a decompression bomb, PDF_ENCRYPTED, PARSE_TIMEOUT), the page cap with the truncated flag, the
// per-page character cap, a hostile file (JavaScript action, embedded file, launch action and a link to a loopback listener) that is parsed with no
// execution, no file access and no network traffic, and the parse-slot bound that keeps a stuck parse from taking more than its slot.
// No test fixture is committed: every document is generated in memory.

using System.Net;
using System.Net.Sockets;
using System.Text;
using AgentPlatform.AgentRunner.Application.Documents;
using AgentPlatform.AgentRunner.Pdf.PdfPig;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Documents;

/// <summary>Tests of the PdfPig adapter.</summary>
public sealed class PdfPigTextExtractorTests
{
    private static PdfPigTextExtractor Extractor(int slots = 2) => new(slots, NullLogger<PdfPigTextExtractor>.Instance);

    private static PdfExtractionLimits Limits(int? maxPages = null, bool tables = true) => new DocumentReadingOptions().ToLimits(maxPages, tables);

    private static Task<PdfExtractionResult> ReadAsync(byte[] bytes, PdfExtractionLimits? limits = null) =>
        Extractor().ExtractAsync(bytes, limits ?? Limits(), CancellationToken.None);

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

    /// <summary>A small file that inflates far beyond the per-stream cap is refused as DOCUMENT_TOO_LARGE, without holding the inflated bytes.</summary>
    [Fact]
    public async Task DecompressionBomb_IsRefused()
    {
        var bomb = TestPdfBuilder.Bomb(200L * 1024 * 1024);
        Assert.True(bomb.Length < 1024 * 1024, "the bomb itself is small: " + bomb.Length);
        var before = GC.GetTotalMemory(forceFullCollection: true);

        var result = await ReadAsync(bomb);

        Assert.Equal(DocumentReadingCodes.DocumentTooLarge, result.ErrorCode);
        Assert.True(GC.GetTotalMemory(forceFullCollection: true) - before < 64L * 1024 * 1024, "the inflated bytes were not kept");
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
        Assert.Equal(7, new DocumentReadingOptions { MaxPages = 7 }.ToLimits(null, true).MaxPages);
        Assert.Equal(3, new DocumentReadingOptions { MaxPages = 7 }.ToLimits(3, true).MaxPages);
        Assert.Equal(DocumentReadingLimits.MaxPages, new DocumentReadingOptions { MaxPages = 0 }.ToLimits(null, true).MaxPages);
    }

    /// <summary>A parse that cannot finish inside its deadline returns PARSE_TIMEOUT (a 1 ms deadline over a 200-page document).</summary>
    [Fact]
    public async Task TightDeadline_IsParseTimeout()
    {
        var pages = Enumerable.Range(1, 200).Select(i => TestPdfBuilder.TextPage("page " + i)).ToList();
        var limits = Limits() with { TotalTimeout = TimeSpan.FromMilliseconds(1) };

        var result = await ReadAsync(TestPdfBuilder.Build(pages), limits);

        Assert.Equal(DocumentReadingCodes.ParseTimeout, result.ErrorCode);
    }

    /// <summary>A stuck parse keeps its one parse slot: later calls wait for a slot and time out instead of starting more threads, and once the stuck parse ends the extractor works again.</summary>
    [Fact]
    public async Task StuckParse_CannotTakeMoreThanItsSlot()
    {
        using var release = new ManualResetEventSlim(false);
        var started = 0;
        var extractor = new PdfPigTextExtractor(1, NullLogger<PdfPigTextExtractor>.Instance, (content, limits, token) =>
        {
            Interlocked.Increment(ref started);
            release.Wait(); // ignores the deadline on purpose: a parse stuck inside one page
            return new PdfExtractionResult(null, 1, new[] { new PdfPageResult(1, "done", Array.Empty<PdfTable>(), 4, false) }, PdfMetadata.Empty, false);
        });
        var pdf = TestPdfBuilder.Invoice();
        var tight = Limits() with { TotalTimeout = TimeSpan.FromMilliseconds(200) };

        var first = await extractor.ExtractAsync(pdf, tight, CancellationToken.None);
        var second = await extractor.ExtractAsync(pdf, tight, CancellationToken.None);
        var third = await extractor.ExtractAsync(pdf, tight, CancellationToken.None);

        Assert.Equal(DocumentReadingCodes.ParseTimeout, first.ErrorCode);
        Assert.Equal(DocumentReadingCodes.ParseTimeout, second.ErrorCode);
        Assert.Equal(DocumentReadingCodes.ParseTimeout, third.ErrorCode);
        Assert.Equal(1, Volatile.Read(ref started)); // only the first call ever got a thread

        release.Set();
        var recovered = await extractor.ExtractAsync(pdf, Limits(), CancellationToken.None);
        Assert.True(recovered.IsOk, recovered.ErrorCode);
        Assert.Equal(2, Volatile.Read(ref started));
    }

    /// <summary>The caller's own cancellation is not turned into a PARSE_TIMEOUT answer.</summary>
    [Fact]
    public async Task CallerCancellation_IsRethrown()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Extractor().ExtractAsync(TestPdfBuilder.Invoice(), Limits(), cts.Token));
    }

    /// <summary>A hostile document (JavaScript open action, an embedded file whose name is a path, a launch action and a link to a loopback listener) is parsed as plain content: the text is read, no file is created, and no network connection is made.</summary>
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
        await Task.Delay(300);
        listener.Stop();
        await accept;

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Contains("Harmless visible text", result.Pages[0].Text, StringComparison.Ordinal);
        Assert.False(File.Exists(marker), "the embedded file or launch target was touched");
        Assert.Equal(0, connections);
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
