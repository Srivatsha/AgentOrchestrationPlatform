// File: CsvCapsTests.cs
// Purpose: TF-C12 CSV caps and encoding rules: a million delimiters stop at column 201, an unterminated quote is a whole-file failure that OnBadRow = skip cannot
// hide, a record over 1 MiB is refused, BOM-less UTF-16 is refused by NUL, invalid UTF-8 is FILE_ENCODING_UNKNOWN, a cell over 32,767 characters, 201 columns,
// 100,001 empty records, and windows-1252 without any global provider registration.
using System.Text;
using AgentPlatform.TabularFiles.Domain;

namespace AgentPlatform.TabularFiles.Tests;

public class CsvCapsTests
{
    [Fact]
    public void MillionDelimiters_StopsAt201_WithSmallAllocation()
    {
        var bytes = HostileFixtures.Get("CsvMillionDelimiters");
        long before = GC.GetAllocatedBytesForCurrentThread();
        var r = T.Domain(bytes);
        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(TableReadCodes.TableTooManyColumns, r.Failure!.Code);
        Assert.True(delta < 8 * 1024 * 1024, "allocated " + delta);
    }

    [Fact]
    public void ManyEmptyDelimiters_AfterColumn200_AreNotAnError()
    {
        var header = string.Join(",", Enumerable.Range(0, 3).Select(i => "h" + i));
        var r = T.Domain(T.Utf8(header + "\n1,2,3" + new string(',', 5000) + "\n"));
        Assert.Equal(new[] { "1", "2", "3" }, T.Grid(r)[0]);
    }

    [Fact]
    public void UnterminatedQuote_WholeFile_NotSkippable()
    {
        var r = T.Domain(HostileFixtures.Get("CsvUnterminatedQuote"), T.Opt(bad: TableOnBadRow.Skip));
        Assert.Equal(TableReadCodes.FileInvalid, r.Failure!.Code);
        Assert.Contains("never ends", r.Failure.Message);
    }

    [Fact]
    public void Record1MiBPlus_Invalid()
    {
        var r = T.Domain(HostileFixtures.Get("CsvRecord1MiB"), T.Opt(bad: TableOnBadRow.Skip));
        Assert.Equal(TableReadCodes.FileInvalid, r.Failure!.Code);
    }

    [Fact]
    public void Utf16LeWithoutBom_NulRefused_UnlessDeclared()
    {
        var bytes = HostileFixtures.Get("Utf16NoBomNul");
        Assert.Equal(TableReadCodes.FileEncodingUnknown, T.Domain(bytes).Failure!.Code);
        var declared = T.Domain(bytes, T.Opt(enc: TableEncoding.Utf16));
        Assert.Equal(new[] { new[] { "1", "2" } }, T.Grid(declared));
    }

    [Fact]
    public void InvalidUtf8_EncodingUnknown_WithExactText()
    {
        var msg = T.Fails(T.Domain(new byte[] { (byte)'a', (byte)'\n', 0xC3, 0x28, (byte)'\n' }), TableReadCodes.FileEncodingUnknown);
        Assert.Equal("This file is not UTF-8 text. Choose its encoding in the step (for example windows-1252).", msg);
        // A truncated multi-byte sequence at the very end is also refused (the decoder is flushed).
        Assert.Equal(TableReadCodes.FileEncodingUnknown, T.Domain(new byte[] { (byte)'a', (byte)'\n', 0xE2, 0x82 }).Failure!.Code);
    }

    [Fact]
    public void NulInWindows1252_IsEncodingUnknown()
    {
        Assert.Equal(TableReadCodes.FileEncodingUnknown, T.Domain(new byte[] { (byte)'a', 0, (byte)'\n' }, T.Opt(enc: TableEncoding.Windows1252)).Failure!.Code);
    }

    [Fact]
    public void Windows1252_NoGlobalProvider()
    {
        var bytes = new byte[] { (byte)'a', (byte)'\n', 0x80, (byte)'\n' };
        var r = T.Domain(bytes, T.Opt(enc: TableEncoding.Windows1252));
        Assert.Equal("" + (char)0x20AC, T.Grid(r)[0][0]);
        // Reading never registered a provider: the code page is still unknown to Encoding.GetEncoding in this process.
        Assert.ThrowsAny<NotSupportedException>(() => Encoding.GetEncoding(1252));
    }

    [Fact]
    public void Cell32768_TooLong_AndBoundaryOk()
    {
        var bad = T.Fails(T.Domain(T.Utf8("a,b\n" + new string('x', 32768) + ",1\n")), TableReadCodes.CellTooLong);
        Assert.Equal("Row 2, column 1 is longer than 32,767 characters.", bad);
        var ok = T.Domain(T.Utf8("a,b\n" + new string('x', 32767) + ",1\n"));
        Assert.Equal(32767, T.Grid(ok)[0][0]!.Length);
        var skip = T.Domain(T.Utf8("a,b\n" + new string('x', 32768) + ",1\ny,2\n"), T.Opt(bad: TableOnBadRow.Skip));
        Assert.Equal(1, skip.SkippedCount);
        Assert.Single(skip.Rows);
    }

    [Fact]
    public void CellTooLong_InAColumnThatIsNotKept_DoesNotFailTheRow()
    {
        var o = new TableReadOptions { Columns = new[] { "b" } };
        var r = T.Domain(T.Utf8("a,b\n" + new string('x', 40000) + ",1\n"), o);
        Assert.Equal(new[] { new[] { "1" } }, T.Grid(r));
    }

    [Fact]
    public void Csv201Columns_Header_And_200Ok()
    {
        string Header(int n) => string.Join(",", Enumerable.Range(0, n).Select(i => "h" + i));
        string Values(int n) => string.Join(",", Enumerable.Range(0, n).Select(i => "v" + i));
        Assert.Equal(TableReadCodes.TableTooManyColumns, T.Domain(T.Utf8(Header(201) + "\n" + Values(201) + "\n")).Failure!.Code);
        var ok = T.Domain(T.Utf8(Header(200) + "\n" + Values(200) + "\n"));
        Assert.Equal(200, ok.Columns.Count);
        var wide = T.Domain(T.Utf8(Header(2) + "\n" + Values(201) + "\n"));
        Assert.Equal("Row 2 has more than 200 columns; the header has 2.", wide.Failure!.Message);
    }

    [Fact]
    public void Csv100001EmptyRecords_TooManyRows()
    {
        Assert.Equal(TableReadCodes.TableTooManyRows, T.Domain(HostileFixtures.Get("CsvEmptyRows100001")).Failure!.Code);
    }

    [Fact]
    public void ManyRecords_WithinCap_AreReadAndStopAtMaxRows()
    {
        var sb = new StringBuilder("a\n");
        for (int i = 0; i < 50_000; i++) sb.Append(i).Append('\n');
        var r = T.Domain(T.Utf8(sb.ToString()), T.Opt(maxRows: 10, more: TableIfMoreRows.TakeFirst));
        Assert.Equal(10, r.Rows.Count);
        Assert.True(r.Truncated);
    }

    [Fact]
    public void DeadlineToken_StopsACsvRead()
    {
        var sb = new StringBuilder("a\n");
        for (int i = 0; i < 200_000; i++) sb.Append("\n");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => T.Domain(T.Utf8(sb.ToString()), null, null, cts.Token));
    }
}
