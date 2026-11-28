// File: CsvReaderTests.cs
// Purpose: RFC 4180 and CSV behaviour tests (brief Definition of done, TF-C12 functional side): quotes, "" escapes, embedded CRLF/LF/CR, all record ends,
// trailing newline or not, empty fields, BOMs (UTF-8, UTF-16 LE and BE), windows-1252, delimiter detection (comma, semicolon, tab, pipe, the tie rule),
// unterminated quote, literal quotes, ROW_COLUMN_COUNT, padding of short rows, header row options and column selection.
using System.Text;
using AgentPlatform.TabularFiles.Domain;

namespace AgentPlatform.TabularFiles.Tests;

public class CsvReaderTests
{
    [Fact]
    public void Simple_HeaderAndRows_AreText()
    {
        var r = T.Domain(T.Utf8("Name,Amount\nAnn,12.50\nBob,7\n"));
        Assert.Equal(new[] { "Name", "Amount" }, T.Fields(r));
        Assert.Equal(new[] { new[] { "Ann", "12.50" }, new[] { "Bob", "7" } }, T.Grid(r));
        Assert.Equal(new[] { 2, 3 }, r.Rows.Select(x => x.RowNumber).ToArray());
        Assert.All(r.Columns, c => Assert.Equal(TableColumnType.Text, c.Type));
        Assert.Equal("csv", r.File!.Format);
        Assert.Equal("comma", r.File.Delimiter);
        Assert.Equal("utf-8", r.File.Encoding);
    }

    [Fact]
    public void QuotedFields_EscapedQuotes_AndEmbeddedDelimiters()
    {
        var r = T.Domain(T.Utf8("a,b\n\"x,y\",\"say \"\"hi\"\"\"\n"));
        Assert.Equal(new[] { new[] { "x,y", "say \"hi\"" } }, T.Grid(r));
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public void EmbeddedNewlines_InsideQuotes_AreKept(string nl)
    {
        var r = T.Domain(T.Utf8("a,b" + nl + "\"line1" + nl + "line2\",z" + nl));
        Assert.Equal(new[] { new[] { "line1" + nl + "line2", "z" } }, T.Grid(r));
        Assert.Equal(2, r.Rows[0].RowNumber);
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public void RecordEnds_CrLfLfAndCr_AllSplitRecords(string nl)
    {
        var r = T.Domain(T.Utf8("a,b" + nl + "1,2" + nl + "3,4" + nl));
        Assert.Equal(new[] { new[] { "1", "2" }, new[] { "3", "4" } }, T.Grid(r));
    }

    [Fact]
    public void TrailingNewline_OrNone_SameRows()
    {
        var withNl = T.Grid(T.Domain(T.Utf8("a,b\n1,2\n")));
        var without = T.Grid(T.Domain(T.Utf8("a,b\n1,2")));
        Assert.Equal(withNl, without);
        Assert.Single(without);
    }

    [Fact]
    public void EmptyFields_AreNull_AndQuotedEmptyIsNull()
    {
        var r = T.Domain(T.Utf8("a,b,c\n1,,3\n,\"\",\n"), T.Opt(skipEmpty: false));
        Assert.Equal(new[] { new[] { "1", null, "3" }, new string?[] { null, null, null } }, T.Grid(r));
    }

    [Fact]
    public void BlankLine_InTheMiddle_IsEmptyRow_Skipped()
    {
        var r = T.Domain(T.Utf8("a,b\n1,2\n\n3,4\n"));
        Assert.Equal(new[] { 2, 4 }, r.Rows.Select(x => x.RowNumber).ToArray());
    }

    [Fact]
    public void BlankLine_KeptWhenSkipEmptyRowsFalse()
    {
        var r = T.Domain(T.Utf8("a,b\n1,2\n\n3,4\n"), T.Opt(skipEmpty: false));
        Assert.Equal(3, r.Rows.Count);
        Assert.Equal(new string?[] { null, null }, T.Grid(r)[1]);
    }

    [Fact]
    public void QuoteInsideUnquotedField_IsLiteral_AndTextAfterClosingQuoteKept()
    {
        var r = T.Domain(T.Utf8("a,b\n5\" pipe,\"ab\"cd\n"));
        Assert.Equal(new[] { new[] { "5\" pipe", "abcd" } }, T.Grid(r));
    }

    [Fact]
    public void Utf8Bom_IsSkipped()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(T.Utf8("Name,Amount\nAnn,1\n")).ToArray();
        var r = T.Domain(bytes);
        Assert.Equal(new[] { "Name", "Amount" }, T.Fields(r));
        Assert.Equal("utf-8", r.File!.Encoding);
    }

    [Fact]
    public void Utf16LeAndBeBoms_Decode()
    {
        var text = "Name,Amount\nAnn,1\n";
        var le = new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes(text)).ToArray();
        var be = new byte[] { 0xFE, 0xFF }.Concat(Encoding.BigEndianUnicode.GetBytes(text)).ToArray();
        foreach (var bytes in new[] { le, be })
        {
            var r = T.Domain(bytes);
            Assert.Equal(new[] { "Name", "Amount" }, T.Fields(r));
            Assert.Equal(new[] { new[] { "Ann", "1" } }, T.Grid(r));
            Assert.Equal("utf-16", r.File!.Encoding);
        }
    }

    [Fact]
    public void Windows1252_Declared_DecodesAndAutoRefusesInvalidUtf8()
    {
        var bytes = new byte[] { (byte)'N', (byte)'\n', (byte)'C', (byte)'a', (byte)'f', 0xE9, (byte)'\n' };
        var declared = T.Domain(bytes, T.Opt(enc: TableEncoding.Windows1252));
        Assert.Equal("Caf" + (char)0xE9, T.Grid(declared)[0][0]);
        Assert.Equal("windows-1252", declared.File!.Encoding);
        T.Fails(T.Domain(bytes), TableReadCodes.FileEncodingUnknown);
    }

    [Theory]
    [InlineData(",", "comma")]
    [InlineData(";", "semicolon")]
    [InlineData("\t", "tab")]
    [InlineData("|", "pipe")]
    public void DelimiterAuto_DetectsEachCandidate(string d, string name)
    {
        var r = T.Domain(T.Utf8($"a{d}b{d}c\n1{d}2{d}3\n4{d}5{d}6\n"));
        Assert.Equal(name, r.File!.Delimiter);
        Assert.Equal(3, r.Columns.Count);
        Assert.Equal(new[] { "4", "5", "6" }, T.Grid(r)[1]);
    }

    [Fact]
    public void DelimiterAuto_Tie_GoesToTheEarlierCandidate()
    {
        // Every row has 2 comma fields and 2 semicolon fields: a tie, comma is listed first.
        var r = T.Domain(T.Utf8("a,b;c\n1,2;3\n4,5;6\n"));
        Assert.Equal("comma", r.File!.Delimiter);
    }

    [Fact]
    public void DelimiterAuto_MoreConsistentRows_Wins_OverEarlierCandidate()
    {
        // Semicolon gives 3 rows of 2 columns, comma only 1.
        var r = T.Domain(T.Utf8("a;b\n1,5;2\n3;4\n"));
        Assert.Equal("semicolon", r.File!.Delimiter);
    }

    [Fact]
    public void DelimiterAuto_NoCandidateQualifies_IsComma()
    {
        var r = T.Domain(T.Utf8("alone\nsingle\n"));
        Assert.Equal("comma", r.File!.Delimiter);
        Assert.Single(r.Columns);
    }

    [Fact]
    public void DelimiterAuto_IgnoresDelimitersInsideQuotes()
    {
        var r = T.Domain(T.Utf8("a;b\n\"1,2,3,4\";x\n\"5,6,7,8\";y\n"));
        Assert.Equal("semicolon", r.File!.Delimiter);
    }

    [Fact]
    public void DelimiterDeclared_OverridesDetection()
    {
        var r = T.Domain(T.Utf8("a|b,c\n1|2,3\n"), T.Opt(delim: TableDelimiter.Pipe));
        Assert.Equal(new[] { "a", "b_c" }, T.Fields(r));
        Assert.Equal("pipe", r.File!.Delimiter);
    }

    [Fact]
    public void UnterminatedQuote_IsFileInvalid_WithRowNumber()
    {
        var msg = T.Fails(T.Domain(T.Utf8("a,b\n1,2\n\"never ends,3\nmore,rows\n")), TableReadCodes.FileInvalid);
        Assert.Equal("This file could not be read as CSV/Excel: a quoted value that starts on row 3 never ends.", msg);
    }

    [Fact]
    public void MoreColumnsThanHeader_IsRowColumnCount_FewerArePadded()
    {
        var bad = T.Domain(T.Utf8("a,b\n1,2,3\n"));
        Assert.Equal("Row 2 has 3 columns; the header has 2.", T.Fails(bad, TableReadCodes.RowColumnCount));
        var ok = T.Domain(T.Utf8("a,b,c\n1\n"));
        Assert.Equal(new[] { new[] { "1", null, null } }, T.Grid(ok));
    }

    [Fact]
    public void TrailingEmptyFields_BeyondHeader_AreNotAnError()
    {
        var r = T.Domain(T.Utf8("a,b,,\n1,2,,\n"));
        Assert.Equal(new[] { "a", "b" }, T.Fields(r));
        Assert.Equal(new[] { new[] { "1", "2" } }, T.Grid(r));
    }

    [Fact]
    public void BadRow_Skip_ListsItAndKeepsGoing()
    {
        var r = T.Domain(T.Utf8("a,b\n1,2\n3,4,5\n6,7\n"), T.Opt(bad: TableOnBadRow.Skip));
        Assert.Equal(2, r.Rows.Count);
        Assert.Equal(1, r.SkippedCount);
        Assert.Equal(3, r.Skipped[0].Row);
        Assert.Equal(TableReadCodes.RowColumnCount, r.Skipped[0].Code);
    }

    [Fact]
    public void HeaderRow_Zero_NamesColumnsColumnN_AndKeepsFirstRowAsData()
    {
        var r = T.Domain(T.Utf8("x,y\n1,2\n"), T.Opt(headerRow: 0));
        Assert.Equal(new[] { "column1", "column2" }, T.Fields(r));
        Assert.Equal(2, r.Rows.Count);
        Assert.Equal(1, r.Rows[0].RowNumber);
    }

    [Fact]
    public void HeaderRow_Three_IgnoresEarlierRows()
    {
        var r = T.Domain(T.Utf8("title\nnotes\na,b\n1,2\n"), T.Opt(headerRow: 3));
        Assert.Equal(new[] { "a", "b" }, T.Fields(r));
        Assert.Equal(4, r.Rows[0].RowNumber);
    }

    [Fact]
    public void HeaderRow_BeyondEnd_IsHeaderRowMissing()
    {
        T.Fails(T.Domain(T.Utf8("a,b\n1,2\n"), T.Opt(headerRow: 9)), TableReadCodes.HeaderRowMissing);
        T.Fails(T.Domain(T.Utf8("")), TableReadCodes.HeaderRowMissing);
    }

    [Fact]
    public void HeaderEmpty_BetweenNamedColumns_IsRefused_WithExactText()
    {
        var msg = T.Fails(T.Domain(T.Utf8("a,,c,d\n1,2,3,4\n")), TableReadCodes.HeaderEmpty);
        Assert.Equal("Column 2 (B) has no name in the header row 1. Name it or set Header row to 0.", msg);
    }

    [Fact]
    public void Columns_Option_KeepsOnlyThose_InThatOrder()
    {
        var o = new TableReadOptions { Columns = new[] { "c", "a" } };
        var r = T.Domain(T.Utf8("a,b,c\n1,2,3\n"), o);
        Assert.Equal(new[] { "c", "a" }, T.Fields(r));
        Assert.Equal(new[] { new[] { "3", "1" } }, T.Grid(r));
        Assert.Equal(new[] { 3, 1 }, r.Columns.Select(c => c.Index).ToArray());
    }

    [Fact]
    public void UnknownColumn_InColumns_IsColumnUnknown()
    {
        var o = new TableReadOptions { Columns = new[] { "zzz" } };
        var msg = T.Fails(T.Domain(T.Utf8("a,b\n1,2\n"), o), TableReadCodes.ColumnUnknown);
        Assert.Equal("Columns names 'zzz', which is not a column. Columns: a, b.", msg);
    }

    [Fact]
    public void MaxRows_Fail_And_TakeFirst()
    {
        var csv = T.Utf8("a\n1\n2\n3\n");
        var fail = T.Fails(T.Domain(csv, T.Opt(maxRows: 2)), TableReadCodes.TableTooManyRows);
        Assert.Contains("more than 2 data rows", fail);
        var take = T.Domain(csv, T.Opt(maxRows: 2, more: TableIfMoreRows.TakeFirst));
        Assert.Equal(2, take.Rows.Count);
        Assert.True(take.Truncated);
        var exact = T.Domain(csv, T.Opt(maxRows: 3));
        Assert.False(exact.Truncated);
        Assert.Equal(3, exact.Rows.Count);
    }

    [Fact]
    public void FormulaLookingText_PassesThroughUnchanged()
    {
        var r = T.Domain(T.Utf8("a\n=HYPERLINK(\"http://x\")\n+1\n-2\n@SUM(A1)\n"));
        Assert.Equal(new[] { "=HYPERLINK(\"http://x\")", "+1", "-2", "@SUM(A1)" }, T.Grid(r).Select(x => x[0]).ToArray());
    }

    [Fact]
    public void ZeroByteFile_And_HeaderOnly()
    {
        var headerOnly = T.Domain(T.Utf8("a,b\n"));
        Assert.Equal(new[] { "a", "b" }, T.Fields(headerOnly));
        Assert.Empty(headerOnly.Rows);
        var none = T.Domain(Array.Empty<byte>(), T.Opt(headerRow: 0));
        Assert.Empty(none.Columns);
    }
}
