// File: XlsxReaderTests.cs
// Purpose: functional xlsx tests (brief Definition of done): shared strings, rich text runs, inline strings, str, booleans, numbers, error cells, formulas
// with and without cached values, dates by built-in and custom formats, 1900 and 1904 tables including serial 60, merged cells, sparse cells by reference,
// cells without r, hidden sheets, first visible sheet, sheet by name, _xHHHH_ escapes, headers and field names through the whole pipeline.
using AgentPlatform.TabularFiles.Domain;
using static AgentPlatform.TabularFiles.Tests.TestXlsxBuilder;

namespace AgentPlatform.TabularFiles.Tests;

public class XlsxReaderTests
{
    private static byte[] OneSheet(params string[] rows) => new TestXlsxBuilder().AddSheet("Sheet1", SheetXml(rows)).Build();

    [Fact]
    public void SharedStrings_Numbers_Booleans_Str_Inline_AreTypedByCell()
    {
        var b = new TestXlsxBuilder();
        int h1 = b.Shared("Name"), h2 = b.Shared("Amount"), h3 = b.Shared("Paid"), h4 = b.Shared("Note"), h5 = b.Shared("Inl");
        int ann = b.Shared("Ann");
        b.AddSheet("Sheet1", SheetXml(
            Row(1, C("A1", "s", h1.ToString()), C("B1", "s", h2.ToString()), C("C1", "s", h3.ToString()), C("D1", "s", h4.ToString()), C("E1", "s", h5.ToString())),
            Row(2, C("A2", "s", ann.ToString()), N("B2", "12.5"), C("C2", "b", "1"), C("D2", "str", "formula text", f: "A2&amp;B2"), Inline("E2", "inline <&> text"))));
        var r = T.Domain(b.Build());
        T.Grid(r);
        Assert.Equal(new[] { "Name", "Amount", "Paid", "Note", "Inl" }, T.Fields(r));
        Assert.Equal(new[] { new[] { "Ann", "12.5", "true", "formula text", "inline <&> text" } }, T.Grid(r));
        Assert.Equal(new[] { TableColumnType.Text, TableColumnType.Number, TableColumnType.Boolean, TableColumnType.Text, TableColumnType.Text }, r.Columns.Select(c => c.Type).ToArray());
        Assert.Equal(TableValueKind.Number, r.Rows[0].Values[1].Kind);
        Assert.Equal(TableValueKind.Boolean, r.Rows[0].Values[2].Kind);
        Assert.Equal("xlsx", r.File!.Format);
        Assert.Equal("1900", r.File.DateSystem);
    }

    [Fact]
    public void RichTextRuns_AreConcatenated_AndPhoneticRunsIgnored()
    {
        var b = new TestXlsxBuilder();
        b.SharedStringsXmlOverride = "<?xml version=\"1.0\"?><sst xmlns=\"" + Main + "\">" +
            "<si><t>Head</t></si><si><r><rPr><b/></rPr><t>Hello </t></r><r><t>World</t></r><rPh sb=\"0\" eb=\"1\"><t>PHONETIC</t></rPh></si></sst>";
        b.SharedStrings.Add("placeholder");
        b.AddSheet("Sheet1", SheetXml(Row(1, C("A1", "s", "0")), Row(2, C("A2", "s", "1"))));
        var r = T.Domain(b.Build());
        Assert.Equal(new[] { new[] { "Hello World" } }, T.Grid(r));
    }

    [Fact]
    public void InlineStringRichRuns_AreConcatenated()
    {
        var sheet = SheetXml(Row(1, Inline("A1", "h")), Row(2, C("A2", "inlineStr", inner: "<is><r><t>a</t></r><r><t>b</t></r><rPh><t>X</t></rPh></is>")));
        var r = T.Domain(new TestXlsxBuilder().AddSheet("S", sheet).Build());
        Assert.Equal("ab", T.Grid(r)[0][0]);
    }

    [Fact]
    public void DateStyles_BuiltInAndCustom_ProduceDatesAndDatetimes_ElapsedStaysNumber()
    {
        var r = T.Domain(new TestXlsxBuilder().AddSheet("S", SheetXml(
            Row(1, Inline("A1", "d"), Inline("B1", "dt"), Inline("C1", "custom"), Inline("D1", "elapsed"), Inline("E1", "plain")),
            Row(2, N("A2", "45000", 1), N("B2", "45000.5", 2), N("C2", "45000.75", 3), N("D2", "1.5", 4), N("E2", "45000", 6)))).Build());
        Assert.Equal(new[] { new[] { "2023-03-15", "2023-03-15T12:00:00", "2023-03-15T18:00:00", "1.5", "45000" } }, T.Grid(r));
        Assert.Equal(new[] { TableColumnType.Date, TableColumnType.Datetime, TableColumnType.Datetime, TableColumnType.Number, TableColumnType.Number }, r.Columns.Select(c => c.Type).ToArray());
    }

    [Theory]
    [InlineData(1d, false, "1900-01-01")]
    [InlineData(59d, false, "1900-02-28")]
    [InlineData(61d, false, "1900-03-01")]
    [InlineData(45000d, false, "2023-03-15")]
    [InlineData(45000.5d, false, "2023-03-15T12:00:00")]
    [InlineData(2958465d, false, "9999-12-31")]
    [InlineData(0d, true, "1904-01-01")]
    [InlineData(1d, true, "1904-01-02")]
    [InlineData(60d, true, "1904-03-01")]
    [InlineData(43538d, true, "2023-03-15")]
    [InlineData(43538.5d, true, "2023-03-15T12:00:00")]
    public void ExcelSerials_ConvertInBothDateSystems(double serial, bool is1904, string expected)
    {
        Assert.True(ExcelDateConverter.TryFormat(serial, is1904 ? DateSystem.D1904 : DateSystem.D1900, out _, out string iso));
        Assert.Equal(expected, iso);
    }

    [Theory]
    [InlineData(60d, false)]
    [InlineData(60.5d, false)]
    [InlineData(-1d, false)]
    [InlineData(2958466d, false)]
    [InlineData(-0.5d, true)]
    [InlineData(2958470d, true)]
    public void ExcelSerials_Invalid_AreRejected(double serial, bool is1904)
    {
        Assert.False(ExcelDateConverter.TryFormat(serial, is1904 ? DateSystem.D1904 : DateSystem.D1900, out _, out _));
    }

    [Fact]
    public void Serial60_InAWorkbook_IsCellDateInvalid_WithCellName()
    {
        var bytes = new TestXlsxBuilder().AddSheet("S", SheetXml(Row(1, Inline("A1", "d")), Row(2, N("A2", "60", 1)))).Build();
        var msg = T.Fails(T.Domain(bytes), TableReadCodes.CellDateInvalid);
        Assert.Equal("Cell A2 holds a date that is not valid.", msg);
    }

    [Fact]
    public void Workbook1904_UsesThe1904System()
    {
        var b = new TestXlsxBuilder { Date1904 = true };
        b.AddSheet("S", SheetXml(Row(1, Inline("A1", "d")), Row(2, N("A2", "43538", 1))));
        var r = T.Domain(b.Build());
        Assert.Equal("2023-03-15", T.Grid(r)[0][0]);
        Assert.Equal("1904", r.File!.DateSystem);
    }

    [Fact]
    public void ErrorCell_IsCellErrorValue_AndSkippableWithOnBadRow()
    {
        var bytes = OneSheet(Row(1, Inline("A1", "a"), Inline("B1", "b")), Row(2, Inline("A2", "x"), C("B2", "e", "#DIV/0!")), Row(3, Inline("A3", "y"), Inline("B3", "z")));
        Assert.Equal("Cell B2 holds a spreadsheet error (#DIV/0!).", T.Fails(T.Domain(bytes), TableReadCodes.CellErrorValue));
        var skipped = T.Domain(bytes, T.Opt(bad: TableOnBadRow.Skip));
        Assert.Single(skipped.Rows);
        Assert.Equal(1, skipped.SkippedCount);
        Assert.Equal(2, skipped.Skipped[0].Row);
    }

    [Fact]
    public void Formula_UsesCachedValue_NeverEvaluated_AndNoValueIsRefused()
    {
        var withValue = OneSheet(Row(1, Inline("A1", "total")), Row(2, N("A2", "99").Replace("<v>", "<f>1+1</f><v>")));
        Assert.Equal("99", T.Grid(T.Domain(withValue))[0][0]);
        var noValue = OneSheet(Row(1, Inline("A1", "a"), Inline("B1", "b"), Inline("C1", "c"), Inline("D1", "d")), Row(12, C("D12", f: "SUM(A1:A2)")));
        Assert.Equal("Cell D12 is a formula with no saved value. Open the file in Excel and save it again.", T.Fails(T.Domain(noValue), TableReadCodes.CellFormulaNoValue));
    }

    [Fact]
    public void MergedCells_ValueIsInTopLeftOnly_OthersEmpty()
    {
        var sheet = "<?xml version=\"1.0\"?><worksheet xmlns=\"" + Main + "\"><sheetData>" +
            Row(1, Inline("A1", "a"), Inline("B1", "b")) + Row(2, Inline("A2", "top-left")) +
            "</sheetData><mergeCells count=\"1\"><mergeCell ref=\"A2:B2\"/></mergeCells></worksheet>";
        var r = T.Domain(new TestXlsxBuilder().AddSheet("S", sheet).Build());
        Assert.Equal(new[] { new[] { "top-left", null } }, T.Grid(r));
    }

    [Fact]
    public void SparseCells_ByReference_AndCellsWithoutR()
    {
        var sheet = SheetXml(Row(1, Inline("A1", "a"), Inline("B1", "b"), Inline("C1", "c")),
            Row(2, Inline("A2", "1"), Inline("C2", "3")),
            "<row><c t=\"inlineStr\"><is><t>x</t></is></c><c t=\"inlineStr\"><is><t>y</t></is></c></row>");
        var r = T.Domain(new TestXlsxBuilder().AddSheet("S", sheet).Build());
        Assert.Equal(new[] { new[] { "1", null, "3" }, new[] { "x", "y", null } }, T.Grid(r));
        Assert.Equal(new[] { 2, 3 }, r.Rows.Select(x => x.RowNumber).ToArray());
    }

    [Fact]
    public void RowsWithoutCells_AndGapRows_AreSkippedByDefault_AndKeptWhenAsked()
    {
        var sheet = SheetXml(Row(1, Inline("A1", "a")), "<row r=\"2\"/>", Row(4, Inline("A4", "x")));
        var bytes = new TestXlsxBuilder().AddSheet("S", sheet).Build();
        var skip = T.Domain(bytes);
        Assert.Equal(new[] { 4 }, skip.Rows.Select(x => x.RowNumber).ToArray());
        var keep = T.Domain(bytes, T.Opt(skipEmpty: false));
        Assert.Equal(new[] { 2, 3, 4 }, keep.Rows.Select(x => x.RowNumber).ToArray());
    }

    [Fact]
    public void Sheets_FirstVisibleByDefault_ByNameExact_CaseInsensitiveOnlyWhenUnique()
    {
        var b = new TestXlsxBuilder();
        b.AddSheet("Hidden", TextSheet(new[] { new[] { "h" }, new[] { "hidden-row" } }), "hidden");
        b.AddSheet("Invoices", TextSheet(new[] { new[] { "h" }, new[] { "invoice-row" } }));
        b.AddSheet("Notes", TextSheet(new[] { new[] { "h" }, new[] { "notes-row" } }));
        var bytes = b.Build();

        var def = T.Domain(bytes);
        Assert.Equal("invoice-row", T.Grid(def)[0][0]);
        Assert.Equal("Invoices", def.File!.Sheet);
        Assert.Equal(new[] { true, false, false }, def.File.Sheets.Select(s => s.Hidden).ToArray());

        Assert.Equal("notes-row", T.Grid(T.Domain(bytes, T.Opt(sheet: "Notes")))[0][0]);
        Assert.Equal("notes-row", T.Grid(T.Domain(bytes, T.Opt(sheet: "nOTES")))[0][0]);
        Assert.Equal("hidden-row", T.Grid(T.Domain(bytes, T.Opt(sheet: "Hidden")))[0][0]);

        var dup = new TestXlsxBuilder();
        dup.AddSheet("Data", TextSheet(new[] { new[] { "h" }, new[] { "1" } }));
        dup.AddSheet("DATA", TextSheet(new[] { new[] { "h" }, new[] { "2" } }));
        Assert.Equal("1", T.Grid(T.Domain(dup.Build(), T.Opt(sheet: "Data")))[0][0]);
        T.Fails(T.Domain(dup.Build(), T.Opt(sheet: "data")), TableReadCodes.SheetNotFound);
    }

    [Fact]
    public void SheetNotFound_ListsTheSheets_WithExactText()
    {
        var b = new TestXlsxBuilder();
        b.AddSheet("Invoices", TextSheet(new[] { new[] { "h" } }));
        b.AddSheet("Notes", TextSheet(new[] { new[] { "h" } }));
        var msg = T.Fails(T.Domain(b.Build(), T.Opt(sheet: "Invoice")), TableReadCodes.SheetNotFound);
        Assert.Equal("There is no sheet named 'Invoice'. Sheets in this file: Invoices, Notes.", msg);
    }

    [Fact]
    public void SheetWithNoRows_IsSheetEmpty()
    {
        var msg = T.Fails(T.Domain(new TestXlsxBuilder().AddSheet("Invoices", SheetXml()).Build()), TableReadCodes.SheetEmpty);
        Assert.Equal("Sheet 'Invoices' has no rows.", msg);
    }

    [Fact]
    public void XHexEscapes_AreDecoded_LoneSurrogatesBecomeReplacement()
    {
        var b = new TestXlsxBuilder();
        b.AddSheet("S", SheetXml(Row(1, Inline("A1", "h")), Row(2, Inline("A2", "a_x0009_b_x005F_x0041_c")), Row(3, Inline("A3", "p_xD83D_q")), Row(4, Inline("A4", "_xD83D__xDE00_"))));
        var g = T.Grid(T.Domain(b.Build()));
        Assert.Equal("a\tb_x0041_c", g[0][0]);
        Assert.Equal("p" + (char)0xFFFD + "q", g[1][0]);
        Assert.Equal("" + (char)0xD83D + (char)0xDE00, g[2][0]);
    }

    [Fact]
    public void HeadersWithSpaces_BecomeFieldNames_AndKeepHeaderText()
    {
        var r = T.Domain(T.Xlsx(new[] { "Invoice Number", "Amount (EUR)" }, new[] { "A-1", "5" }));
        Assert.Equal(new[] { "Invoice_Number", "Amount_EUR" }, T.Fields(r));
        Assert.Equal(new[] { "Invoice Number", "Amount (EUR)" }, r.Columns.Select(c => c.Header).ToArray());
    }

    [Fact]
    public void XlsxCell_BeyondHeaderWidth_IsRowColumnCount()
    {
        var bytes = OneSheet(Row(1, Inline("A1", "a"), Inline("B1", "b")), Row(2, Inline("A2", "1"), Inline("B2", "2"), Inline("C2", "3")));
        Assert.Equal("Row 2 has 3 columns; the header has 2.", T.Fails(T.Domain(bytes), TableReadCodes.RowColumnCount));
    }

    [Fact]
    public void HeaderRow_Two_And_Zero_OnXlsx()
    {
        var bytes = OneSheet(Row(1, Inline("A1", "title"), Inline("B1", "t2")), Row(2, Inline("A2", "h1"), Inline("B2", "h2")), Row(3, Inline("A3", "1"), Inline("B3", "2")));
        var two = T.Domain(bytes, T.Opt(headerRow: 2));
        Assert.Equal(new[] { "h1", "h2" }, T.Fields(two));
        Assert.Equal(3, two.Rows[0].RowNumber);
        var zero = T.Domain(bytes, T.Opt(headerRow: 0));
        Assert.Equal(new[] { "column1", "column2" }, T.Fields(zero));
        Assert.Equal(3, zero.Rows.Count);
    }

    [Fact]
    public void IsoDateCell_TypeD_IsParsed()
    {
        var bytes = OneSheet(Row(1, Inline("A1", "d"), Inline("B1", "t")), Row(2, C("A2", "d", "2024-05-06"), C("B2", "d", "2024-05-06T07:08:09")));
        Assert.Equal(new[] { new[] { "2024-05-06", "2024-05-06T07:08:09" } }, T.Grid(T.Domain(bytes)));
    }

    [Fact]
    public void FormatAuto_ZipSignature_IsXlsx_AndDeclaredMismatchIsAnError()
    {
        var bytes = T.Xlsx(new[] { "a" }, new[] { "1" });
        Assert.Equal("xlsx", T.Domain(bytes).File!.Format);
        T.Fails(T.Domain(bytes, new TableReadOptions { Format = TableFormat.Csv }), TableReadCodes.FileInvalid);
        T.Fails(T.Domain(T.Utf8("a\n1\n"), new TableReadOptions { Format = TableFormat.Xlsx }), TableReadCodes.FileInvalid);
    }

    [Fact]
    public void WorkbookWithoutStylesOrSharedStrings_Reads()
    {
        var b = new TestXlsxBuilder { StylesXml = null };
        b.AddSheet("S", TextSheet(new[] { new[] { "a" }, new[] { "1" } }));
        Assert.Equal("1", T.Grid(T.Domain(b.Build()))[0][0]);
    }
}
