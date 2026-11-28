// File: ShaperAndReaderTests.cs
// Purpose: TF-C13 (output budget and JSON shape), TF-C14 (deadline mapping), TF-C16 (values stay data), TF-C24 (exception mapping), TF-C03 (sniffing matrix),
// TF-C02 (reader-level type gate) and TF-C15 (allocation bounds over the hostile corpus and a realistic workbook).
using System.Text;
using System.Text.Json;
using System.Xml;
using AgentPlatform.TabularFiles.Application;
using AgentPlatform.TabularFiles.Domain;

namespace AgentPlatform.TabularFiles.Tests;

public class ShaperAndReaderTests
{
    private static TableReadResult Rows(int count, Func<int, string> value, string header = "h")
    {
        var cols = new[] { new TableColumn("h", header, TableColumnType.Text, 1) };
        var rows = Enumerable.Range(0, count).Select(i => new TableRowData(i + 2, new[] { TableValue.OfText(value(i)) })).ToList();
        return TableReadResult.Ok(cols, rows, false, Array.Empty<SkippedRow>(), 0, new TableFileFacts("csv", 10, null, Array.Empty<SheetInfo>(), "comma", "utf-8", null));
    }

    // ---- TF-C13 ----

    [Fact]
    public void Shape_MatchesTheD1Output()
    {
        var o = T.Read(T.Utf8("Invoice Number,Amount\nA-1,5\nB-2,\n"), new TableReadOptions { ColumnTypes = new[] { new ColumnTypeDeclaration("Amount", TableColumnType.Number) } });
        using var doc = T.Json(o);
        var root = doc.RootElement;
        Assert.Equal(2, root.GetProperty("rowCount").GetInt32());
        var row0 = root.GetProperty("rows")[0];
        Assert.Equal(2, row0.GetProperty("_row").GetInt32());
        Assert.Equal("A-1", row0.GetProperty("Invoice_Number").GetString());
        Assert.Equal(5, row0.GetProperty("Amount").GetDouble());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("rows")[1].GetProperty("Amount").ValueKind);
        var col = root.GetProperty("columns")[0];
        Assert.Equal("Invoice_Number", col.GetProperty("field").GetString());
        Assert.Equal("Invoice Number", col.GetProperty("header").GetString());
        Assert.Equal("text", col.GetProperty("type").GetString());
        Assert.Equal(1, col.GetProperty("index").GetInt32());
        Assert.False(root.GetProperty("truncated").GetBoolean());
        Assert.Equal(0, root.GetProperty("skippedCount").GetInt32());
        var file = root.GetProperty("file");
        Assert.Equal("csv", file.GetProperty("format").GetString());
        Assert.Equal("comma", file.GetProperty("delimiter").GetString());
        Assert.Equal("utf-8", file.GetProperty("encoding").GetString());
        Assert.True(root.GetProperty("untrusted").GetBoolean());
        Assert.Equal(new TabularReadFacts("csv", file.GetProperty("sizeBytes").GetInt64(), 2, 2, 0, false), o.Facts);
    }

    [Fact]
    public void Shape_Xlsx_FileFactsAndSkipped()
    {
        var b = new TestXlsxBuilder { Date1904 = false };
        b.AddSheet("Invoices", TestXlsxBuilder.SheetXml(TestXlsxBuilder.Row(1, TestXlsxBuilder.Inline("A1", "a")), TestXlsxBuilder.Row(2, TestXlsxBuilder.C("A2", "e", "#N/A"))));
        b.AddSheet("Notes", TestXlsxBuilder.SheetXml(), "hidden");
        var o = T.Read(b.Build(), new TableReadOptions { OnBadRow = TableOnBadRow.Skip });
        using var doc = T.Json(o);
        var file = doc.RootElement.GetProperty("file");
        Assert.Equal("xlsx", file.GetProperty("format").GetString());
        Assert.Equal("Invoices", file.GetProperty("sheet").GetString());
        Assert.Equal("1900", file.GetProperty("dateSystem").GetString());
        Assert.True(file.GetProperty("sheets")[1].GetProperty("hidden").GetBoolean());
        var sk = doc.RootElement.GetProperty("skipped")[0];
        Assert.Equal(2, sk.GetProperty("row").GetInt32());
        Assert.Equal("CELL_ERROR_VALUE", sk.GetProperty("code").GetString());
        Assert.False(file.TryGetProperty("delimiter", out _));
    }

    [Fact]
    public void Cap256KiB_ExactBoundary()
    {
        var r = Rows(10, i => new string('x', 1000 + i));
        string json = TableJsonShaper.Shape(r, TableReadLimits.MaxOutputBytes, out int size);
        Assert.Equal(Encoding.UTF8.GetByteCount(json), size);
        Assert.Equal(size, TableJsonShaper.Shape(r, size, out _).Length);
        var ex = Assert.Throws<TableReadException>(() => TableJsonShaper.Shape(r, size - 1, out _));
        Assert.Equal(TableReadCodes.TableTooLarge, ex.Code);
    }

    [Fact]
    public void Cap_NeverExceeds256KiB_EvenWhenConfiguredHigher()
    {
        var r = Rows(300, i => new string('y', 1000));
        var ex = Assert.Throws<TableReadException>(() => TableJsonShaper.Shape(r, 10 * 1024 * 1024, out _));
        Assert.Equal(TableReadCodes.TableTooLarge, ex.Code);
        Assert.Equal("The rows are more than 256 KB as data; this step passes at most 256 KB to the next step. Keep fewer columns (Columns) or rows (Max rows).", ex.Message);
    }

    [Fact]
    public void EscapingCountedNotCharacters()
    {
        // 30,000 control characters are 30,000 chars but 180,000 bytes escaped: 2 rows fit in 256 KiB by chars, not by bytes.
        var r = Rows(2, _ => new string((char)1, 30_000));
        var ex = Assert.Throws<TableReadException>(() => TableJsonShaper.Shape(r, TableReadLimits.MaxOutputBytes, out _));
        Assert.Equal(TableReadCodes.TableTooLarge, ex.Code);
        Assert.Equal(TableReadCodes.TableTooLarge, T.Read(T.Utf8("h\n" + new string((char)1, 30000) + "\n" + new string((char)1, 30000) + "\n")).Failure!.Code);
    }

    [Fact]
    public void Aborts_WithoutMaterialising()
    {
        string big = new string('z', 32767);
        var cols = Enumerable.Range(0, 200).Select(i => new TableColumn("c" + i, "c" + i, TableColumnType.Text, i + 1)).ToList();
        var row = new TableValue[200];
        for (int i = 0; i < 200; i++) row[i] = TableValue.OfText(big);
        var rows = Enumerable.Range(0, 500).Select(i => new TableRowData(i + 2, row)).ToList();
        var r = TableReadResult.Ok(cols, rows, false, Array.Empty<SkippedRow>(), 0, new TableFileFacts("csv", 1, null, Array.Empty<SheetInfo>(), "comma", "utf-8", null));
        long before = GC.GetAllocatedBytesForCurrentThread();
        var ex = Assert.Throws<TableReadException>(() => TableJsonShaper.Shape(r, TableReadLimits.MaxOutputBytes, out _));
        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(TableReadCodes.TableTooLarge, ex.Code);
        Assert.True(delta < 32 * 1024 * 1024, "allocated " + delta);
    }

    [Fact]
    public void NaN_Infinity_1e400_NeverReachTheJsonWriter()
    {
        var sheet = TestXlsxBuilder.SheetXml(TestXlsxBuilder.Row(1, TestXlsxBuilder.Inline("A1", "n")), TestXlsxBuilder.Row(2, TestXlsxBuilder.N("A2", "1e400")));
        Assert.Equal(TableReadCodes.CellTypeMismatch, T.Read(new TestXlsxBuilder().AddSheet("S", sheet).Build()).Failure!.Code);
        foreach (string bad in new[] { "NaN", "INF", "-INF", "Infinity" })
        {
            var s = TestXlsxBuilder.SheetXml(TestXlsxBuilder.Row(1, TestXlsxBuilder.Inline("A1", "n")), TestXlsxBuilder.Row(2, TestXlsxBuilder.N("A2", bad)));
            Assert.Equal(TableReadCodes.CellTypeMismatch, T.Read(new TestXlsxBuilder().AddSheet("S", s).Build()).Failure!.Code);
        }
        var big = TableJsonShaper.Shape(Rows(1, _ => "x"), TableReadLimits.MaxOutputBytes, out _);
        Assert.NotEmpty(big);
    }

    [Fact]
    public void LoneSurrogate_InAValue_IsRepaired_NotCrashing()
    {
        var r = Rows(1, _ => "a" + (char)0xD83D + "b", "h" + (char)0xDE00);
        string json = TableJsonShaper.Shape(r, TableReadLimits.MaxOutputBytes, out _);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("a" + (char)0xFFFD + "b", doc.RootElement.GetProperty("rows")[0].GetProperty("h").GetString());
    }

    // ---- TF-C16 values stay data ----

    [Fact]
    public void LeadingFormulaCharacters_Unchanged_InCsvAndXlsx()
    {
        string[] values = { "=HYPERLINK(\"http://x\",\"y\")", "+1+1", "-2+3", "@SUM(A1)", "\tTAB" };
        var xlsx = T.Domain(T.Xlsx(new[] { new[] { "v" } }.Concat(values.Select(v => new[] { v })).ToArray()));
        Assert.Equal(values, T.Grid(xlsx).Select(x => x[0]).ToArray());
        var o = T.Read(T.Utf8("v\n" + string.Join("\n", values.Where(v => !v.Contains('\r') && !v.Contains('\t')).Select(v => "\"" + v.Replace("\"", "\"\"") + "\"")) + "\n"));
        using var doc = T.Json(o);
        Assert.Equal("=HYPERLINK(\"http://x\",\"y\")", doc.RootElement.GetProperty("rows")[0].GetProperty("v").GetString());
    }

    [Fact]
    public void FormulaCells_CachedValueOnly()
    {
        var sheet = TestXlsxBuilder.SheetXml(TestXlsxBuilder.Row(1, TestXlsxBuilder.Inline("A1", "v")),
            TestXlsxBuilder.Row(2, "<c r=\"A2\" t=\"str\"><f>HYPERLINK(\"http://evil\",\"x\")</f><v>cached</v></c>"));
        Assert.Equal("cached", T.Grid(T.Domain(new TestXlsxBuilder().AddSheet("S", sheet).Build()))[0][0]);
    }

    [Fact]
    public void UntrustedFlagAlwaysPresent()
    {
        foreach (var bytes in new[] { T.Utf8("a\n1\n"), T.Xlsx(new[] { "a" }, new[] { "1" }), T.Utf8("a\n") })
        {
            using var doc = T.Json(T.Read(bytes));
            Assert.True(doc.RootElement.GetProperty("untrusted").GetBoolean());
        }
    }

    // ---- TF-C24 and TF-C14 ----

    [Fact]
    public void FaultInjection_EveryExceptionMapped_NoMessageEscapes()
    {
        const string marker = "SECRET-PATH-C:\\windows\\marker";
        Exception[] faults =
        {
            new InvalidDataException(marker), new IOException(marker), new XmlException(marker), new FormatException(marker), new OverflowException(marker),
            new NotSupportedException(marker), new ArgumentException(marker), new InvalidOperationException(marker), new NullReferenceException(marker),
            new IndexOutOfRangeException(marker), new KeyNotFoundException(marker), new DecoderFallbackException(marker), new UnauthorizedAccessException(marker),
            new InsufficientExecutionStackException(marker), new ArithmeticException(marker)
        };
        foreach (var fault in faults)
        {
            var reader = new TabularFileReader(TableReadLimits.MaxOutputBytes, (_, _, _, _) => throw fault);
            var o = reader.Read(new byte[] { 1 }, null, new TableReadOptions(), CancellationToken.None);
            Assert.False(o.Succeeded);
            Assert.Equal(TableReadCodes.FileInvalid, o.Failure!.Code);
            Assert.DoesNotContain("marker", o.Failure.Message);
            Assert.DoesNotContain("SECRET", o.Failure.Message);
            Assert.Equal(fault.GetType().Name, o.UnexpectedExceptionType);
        }
    }

    [Fact]
    public void Cancellation_IsTimeout_NotRetried()
    {
        var reader = new TabularFileReader(TableReadLimits.MaxOutputBytes, (_, _, _, _) => throw new OperationCanceledException());
        var o = reader.Read(new byte[] { 1 }, null, new TableReadOptions(), CancellationToken.None);
        Assert.Equal(TableReadCodes.TableReadTimeout, o.Failure!.Code);
        Assert.Equal("Reading the file took longer than 30 seconds.", o.Failure.Message);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Equal(TableReadCodes.TableReadTimeout, T.Read(T.Xlsx(new[] { "a" }, new[] { "1" }), null, null, cts.Token).Failure!.Code);
        Assert.Equal(TableReadCodes.TableReadTimeout, T.Read(T.Utf8("a\n1\n"), null, null, cts.Token).Failure!.Code);
    }

    [Fact]
    public void SlowNonCellContent_Timeout_HugeExtLst()
    {
        var bomb = HostileFixtures.Get("LyingBomb");
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(1);
        // Whatever stops it first (the deadline or the ratio cap), the read ends quickly with a coded failure.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var o = T.Read(bomb, null, null, cts.Token);
        Assert.False(o.Succeeded);
        Assert.Contains(o.Failure!.Code, new[] { TableReadCodes.TableReadTimeout, TableReadCodes.FileUnsafe });
        Assert.True(sw.ElapsedMilliseconds < 5000);
    }

    // ---- TF-C03 / TF-C02 ----

    [Fact]
    public void SnifferMatrix()
    {
        var ole = new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0 };
        Assert.Equal(SniffedKind.LegacyXls, TabularFormatSniffer.Sniff(ole));
        Assert.Equal(SniffedKind.EncryptedOle2, TabularFormatSniffer.Sniff(ole.Concat(Encoding.Unicode.GetBytes("EncryptedPackage")).ToArray()));
        Assert.Equal(SniffedKind.Xlsx, TabularFormatSniffer.Sniff(new byte[] { 0x50, 0x4B, 3, 4, 0 }));
        Assert.Equal(SniffedKind.EmptyZip, TabularFormatSniffer.Sniff(new byte[] { 0x50, 0x4B, 5, 6, 0 }));
        Assert.Equal(SniffedKind.NotATable, TabularFormatSniffer.Sniff(Encoding.ASCII.GetBytes("\n\n%PDF-1.4")));
        Assert.Equal(SniffedKind.NotATable, TabularFormatSniffer.Sniff(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));
        Assert.Equal(SniffedKind.NotATable, TabularFormatSniffer.Sniff(new byte[] { 0xFF, 0xD8, 0xFF }));
        Assert.Equal(SniffedKind.NotATable, TabularFormatSniffer.Sniff(new byte[] { 0x49, 0x49, 0x2A, 0x00 }));
        Assert.Equal(SniffedKind.NotATable, TabularFormatSniffer.Sniff(Encoding.ASCII.GetBytes("GIF89a")));
        Assert.Equal(SniffedKind.Csv, TabularFormatSniffer.Sniff(Encoding.ASCII.GetBytes("a,b\n1,2")));
        Assert.Equal(SniffedKind.Csv, TabularFormatSniffer.Sniff(Array.Empty<byte>()));
    }

    [Fact]
    public void StoredTypeAuthoritative_AndReaderLevelTypeGate()
    {
        var xlsx = T.Xlsx(new[] { "a" }, new[] { "1" });
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(xlsx, null, "text/csv").Failure!.Code);
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(T.Utf8("a\n1\n"), null, TabularTableReader.XlsxContentType).Failure!.Code);
        Assert.True(T.Read(xlsx, null, TabularTableReader.XlsxContentType).Succeeded);
        Assert.True(T.Read(T.Utf8("a\n1\n"), null, "text/csv; charset=utf-8").Succeeded);
        Assert.True(T.Read(xlsx, null, "application/octet-stream").Succeeded);
        Assert.Equal(TableReadCodes.FileNotFound, T.Read(xlsx, null, "application/zip").Failure!.Code);
        foreach (var type in new[] { "application/pdf", "image/png", "image/jpeg", "image/tiff", "application/json" })
            Assert.Equal(TableReadCodes.FileNotATable, T.Read(T.Utf8("a\n1\n"), null, type).Failure!.Code);
    }

    // ---- TF-C15 allocation bounds ----

    [Theory]
    [MemberData(nameof(CorpusData))]
    public void HostileCorpus_AllocationUnder512MiB_AndEndsQuickly(string name)
    {
        var bytes = HostileFixtures.Get(name);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var o = T.Read(bytes, null, null, cts.Token);
        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.False(o.Succeeded, name + " should be refused");
        Assert.True(delta < 512L * 1024 * 1024, name + " allocated " + delta);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30), name);
    }

    /// <summary>The corpus names for the theory.</summary>
    public static IEnumerable<object[]> CorpusData() => HostileFixtures.Corpus;

    [Fact]
    public void RealisticWorkbook_Under64MiB()
    {
        var b = new TestXlsxBuilder();
        var rows = new List<string[]> { Enumerable.Range(0, 10).Select(i => "Column " + i).ToArray() };
        for (int r = 0; r < 500; r++) rows.Add(Enumerable.Range(0, 10).Select(c => "value " + r + "/" + c).ToArray());
        b.AddSheet("Data", TestXlsxBuilder.TextSheet(rows.ToArray()));
        var bytes = b.Build();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var o = T.Read(bytes);
        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(o.Succeeded, o.Failure?.Message);
        Assert.Equal(500, o.Facts!.RowCount);
        Assert.True(delta < 64L * 1024 * 1024, "allocated " + delta);
    }

    [Fact]
    public void TooManyRows_Message_AndTruncatedOutput()
    {
        var sb = new StringBuilder("a\n");
        for (int i = 0; i < 501; i++) sb.Append(i).Append('\n');
        Assert.Equal(TableReadCodes.TableTooManyRows, T.Read(T.Utf8(sb.ToString())).Failure!.Code);
        var take = T.Read(T.Utf8(sb.ToString()), new TableReadOptions { IfMoreRows = TableIfMoreRows.TakeFirst });
        using var doc = T.Json(take);
        Assert.Equal(500, doc.RootElement.GetProperty("rowCount").GetInt32());
        Assert.True(doc.RootElement.GetProperty("truncated").GetBoolean());
    }
}
