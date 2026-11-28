// File: TypesAndMessagesTests.cs
// Purpose: declared and natural types (brief D3) and the exact D4 texts, plus the field-name rule (D1/D2), the code table (TF-C17) and the options parser.
using System.Text;
using AgentPlatform.TabularFiles.Domain;

namespace AgentPlatform.TabularFiles.Tests;

public class TypesAndMessagesTests
{
    private static ColumnTypeDeclaration D(string n, TableColumnType t) => new(n, t);

    private static TableReadOptions Typed(params ColumnTypeDeclaration[] types) => new() { ColumnTypes = types };

    [Fact]
    public void DeclaredTypes_FromCsvText_ConvertAndShowInColumns()
    {
        var csv = "t,n,i,b,d,dt\nabc,12.5,7,Yes,2024-05-06,2024-05-06T07:08\n";
        var r = T.Domain(T.Utf8(csv), Typed(D("t", TableColumnType.Text), D("n", TableColumnType.Number), D("i", TableColumnType.Integer),
            D("b", TableColumnType.Boolean), D("d", TableColumnType.Date), D("dt", TableColumnType.Datetime)));
        Assert.Equal(new[] { new[] { "abc", "12.5", "7", "true", "2024-05-06", "2024-05-06T07:08:00" } }, T.Grid(r));
        Assert.Equal(new[] { TableValueKind.Text, TableValueKind.Number, TableValueKind.Integer, TableValueKind.Boolean, TableValueKind.Date, TableValueKind.DateTime }, r.Rows[0].Values.Select(v => v.Kind).ToArray());
        Assert.Equal(new[] { TableColumnType.Text, TableColumnType.Number, TableColumnType.Integer, TableColumnType.Boolean, TableColumnType.Date, TableColumnType.Datetime }, r.Columns.Select(c => c.Type).ToArray());
    }

    [Fact]
    public void DeclaredTypes_MatchByHeaderTextOrFieldName()
    {
        var r = T.Domain(T.Utf8("Invoice Number,Amount\nA,5\n"), Typed(D("Amount", TableColumnType.Number), D("invoice_number", TableColumnType.Text)));
        Assert.Equal(TableColumnType.Number, r.Columns[1].Type);
        var byHeader = T.Domain(T.Utf8("Invoice Number,Amount\nA,5\n"), Typed(D("Invoice Number", TableColumnType.Text)));
        Assert.Equal(TableColumnType.Text, byHeader.Columns[0].Type);
    }

    [Fact]
    public void DecimalComma_And_NoThousandsSeparators()
    {
        var o = new TableReadOptions { DecimalSeparator = TableDecimalSeparator.Comma, ColumnTypes = new[] { D("n", TableColumnType.Number) } };
        Assert.Equal("1234.56", T.Grid(T.Domain(T.Utf8("n\n\"1234,56\"\n"), o))[0][0]);
        T.Fails(T.Domain(T.Utf8("n\n\"1.234,56\"\n"), o), TableReadCodes.CellTypeMismatch);
        T.Fails(T.Domain(T.Utf8("n\n\"1,234.56\"\n"), Typed(D("n", TableColumnType.Number))), TableReadCodes.CellTypeMismatch);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1e5")]
    [InlineData("+5")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1e400")]
    [InlineData("-")]
    [InlineData(".5")]
    [InlineData("5.")]
    [InlineData("1 000")]
    public void Number_Mismatches_NeverReachJson(string text)
    {
        var outcome = T.Read(T.Utf8("n\n\"" + text + "\"\n"), Typed(D("n", TableColumnType.Number)));
        Assert.Equal(TableReadCodes.CellTypeMismatch, outcome.Failure!.Code);
    }

    [Fact]
    public void MismatchMessage_IsExact_AndExcerptIsCutAtFortyCharacters()
    {
        var csv = "Inv,Amount\nA,5\nB,abc\n";
        var msg = T.Fails(T.Domain(T.Utf8(csv), Typed(D("Amount", TableColumnType.Number))), TableReadCodes.CellTypeMismatch);
        Assert.Equal("Row 3, column Amount: 'abc' is not a number.", msg);
        var long50 = new string('z', 50);
        var longMsg = T.Fails(T.Domain(T.Utf8("Amount\n" + long50 + "\n"), Typed(D("Amount", TableColumnType.Number))), TableReadCodes.CellTypeMismatch);
        Assert.Equal("Row 2, column Amount: '" + new string('z', 40) + "' is not a number.", longMsg);
    }

    [Fact]
    public void Integer_MustBeWhole_AndWithinTwoToThe53()
    {
        var o = Typed(D("i", TableColumnType.Integer));
        Assert.Equal("9007199254740992", T.Grid(T.Domain(T.Utf8("i\n9007199254740992\n"), o))[0][0]);
        T.Fails(T.Domain(T.Utf8("i\n9007199254740993\n"), o), TableReadCodes.CellTypeMismatch);
        T.Fails(T.Domain(T.Utf8("i\n1.5\n"), o), TableReadCodes.CellTypeMismatch);
        Assert.Equal("-3", T.Grid(T.Domain(T.Utf8("i\n-3\n"), o))[0][0]);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("FALSE", false)]
    [InlineData("yes", true)]
    [InlineData("No", false)]
    [InlineData("1", true)]
    [InlineData("0", false)]
    public void Boolean_Words(string text, bool expected)
    {
        var r = T.Domain(T.Utf8("b\n" + text + "\n"), Typed(D("b", TableColumnType.Boolean)));
        Assert.Equal(expected ? "true" : "false", T.Grid(r)[0][0]);
    }

    [Fact]
    public void Boolean_Mismatch()
    {
        var msg = T.Fails(T.Domain(T.Utf8("b\nmaybe\n"), Typed(D("b", TableColumnType.Boolean))), TableReadCodes.CellTypeMismatch);
        Assert.StartsWith("Row 2, column b: 'maybe' is not a boolean", msg);
    }

    [Fact]
    public void Dates_IsoByDefault_ExactFormatWhenGiven()
    {
        var o = Typed(D("d", TableColumnType.Date));
        T.Fails(T.Domain(T.Utf8("d\n27/11/2026\n"), o), TableReadCodes.CellTypeMismatch);
        var withFormat = new TableReadOptions { DateFormat = "dd/MM/yyyy", ColumnTypes = new[] { D("d", TableColumnType.Date) } };
        Assert.Equal("2026-11-27", T.Grid(T.Domain(T.Utf8("d\n27/11/2026\n"), withFormat))[0][0]);
        T.Fails(T.Domain(T.Utf8("d\n2026-11-27\n"), withFormat), TableReadCodes.CellTypeMismatch);
        T.Fails(T.Domain(T.Utf8("d\n2026-13-45\n"), o), TableReadCodes.CellTypeMismatch);
        T.Fails(T.Domain(T.Utf8("d\n2026-11-27T10:00\n"), o), TableReadCodes.CellTypeMismatch);
    }

    [Fact]
    public void Xlsx_DeclaredTypes_OnNumbersAndText()
    {
        var sheet = TestXlsxBuilder.SheetXml(
            TestXlsxBuilder.Row(1, TestXlsxBuilder.Inline("A1", "n"), TestXlsxBuilder.Inline("B1", "t"), TestXlsxBuilder.Inline("C1", "d"), TestXlsxBuilder.Inline("D1", "dd")),
            TestXlsxBuilder.Row(2, TestXlsxBuilder.N("A2", "5"), TestXlsxBuilder.N("B2", "12.5"), TestXlsxBuilder.N("C2", "45000"), TestXlsxBuilder.Inline("D2", "2024-01-02")));
        var o = Typed(D("n", TableColumnType.Text), D("t", TableColumnType.Integer), D("d", TableColumnType.Date), D("dd", TableColumnType.Date));
        var failInt = T.Domain(new TestXlsxBuilder().AddSheet("S", sheet).Build(), o);
        Assert.Equal(TableReadCodes.CellTypeMismatch, failInt.Failure!.Code);
        var o2 = Typed(D("n", TableColumnType.Text), D("t", TableColumnType.Number), D("d", TableColumnType.Date), D("dd", TableColumnType.Date));
        var r = T.Domain(new TestXlsxBuilder().AddSheet("S", sheet).Build(), o2);
        Assert.Equal(new[] { new[] { "5", "12.5", "2023-03-15", "2024-01-02" } }, T.Grid(r));
    }

    [Fact]
    public void NaturalType_Mixed_WhenValuesDiffer()
    {
        var sheet = TestXlsxBuilder.SheetXml(TestXlsxBuilder.Row(1, TestXlsxBuilder.Inline("A1", "m")),
            TestXlsxBuilder.Row(2, TestXlsxBuilder.N("A2", "5")), TestXlsxBuilder.Row(3, TestXlsxBuilder.Inline("A3", "text")));
        var r = T.Domain(new TestXlsxBuilder().AddSheet("S", sheet).Build());
        Assert.Equal(TableColumnType.Mixed, r.Columns[0].Type);
    }

    [Fact]
    public void ColumnTypes_UnknownName_IsColumnUnknown_WithExactText()
    {
        var msg = T.Fails(T.Domain(T.Utf8("Invoice Number,Amount\nA,5\n"), Typed(D("Amout", TableColumnType.Number))), TableReadCodes.ColumnUnknown);
        Assert.Equal("ColumnTypes names 'Amout', which is not a column. Columns: Invoice_Number, Amount.", msg);
    }

    [Fact]
    public void BadRowSkipped_TypeMismatch_ListedWithMessage()
    {
        var r = T.Domain(T.Utf8("n\n1\nx\n3\n"), new TableReadOptions { OnBadRow = TableOnBadRow.Skip, ColumnTypes = new[] { D("n", TableColumnType.Number) } });
        Assert.Equal(2, r.Rows.Count);
        Assert.Equal(new[] { 3 }, r.Skipped.Select(s => s.Row).ToArray());
        Assert.Equal("Row 3, column n: 'x' is not a number.", r.Skipped[0].Message);
    }

    [Fact]
    public void Skipped_ListIsCappedAt100_CountIsExact()
    {
        var sb = new StringBuilder("n\n");
        for (int i = 0; i < 250; i++) sb.Append("x\n");
        var r = T.Domain(T.Utf8(sb.ToString()), new TableReadOptions { OnBadRow = TableOnBadRow.Skip, ColumnTypes = new[] { D("n", TableColumnType.Number) } });
        Assert.Equal(250, r.SkippedCount);
        Assert.Equal(100, r.Skipped.Count);
    }

    // ---- field names ----

    [Theory]
    [InlineData("Invoice Number", "Invoice_Number")]
    [InlineData("  Total  ", "Total")]
    [InlineData("Amount (EUR)", "Amount_EUR")]
    [InlineData("a - b -- c", "a_b_c")]
    [InlineData("2024 Sales", "_2024_Sales")]
    [InlineData("__x__", "x")]
    [InlineData("###", "column3")]
    [InlineData("", "column3")]
    public void FieldName_Sanitize(string header, string expected) => Assert.Equal(expected, FieldNameRule.Sanitize(header, 3));

    [Fact]
    public void FieldName_Cut_At64()
    {
        Assert.Equal(64, FieldNameRule.Sanitize(new string('a', 100), 1).Length);
    }

    [Fact]
    public void FieldName_Clashes_GetSuffixes_CaseInsensitive_InColumnOrder()
    {
        var names = FieldNameRule.Build(new string?[] { "A b", "a_b", "A-B", "x", "X" });
        Assert.Equal(new[] { "A_b", "a_b_2", "A_B_3", "x", "X_2" }, names);
    }

    [Fact]
    public void FieldName_ClashSuffix_KeepsWithin64()
    {
        var longName = new string('a', 70);
        var names = FieldNameRule.Build(new string?[] { longName, longName });
        Assert.Equal(64, names[0].Length);
        Assert.Equal(64, names[1].Length);
        Assert.EndsWith("_2", names[1]);
    }

    [Fact]
    public void FieldName_ReservedRow_NeverUsed()
    {
        var names = FieldNameRule.Build(new string?[] { "_row", "row", "_ROW_" });
        Assert.DoesNotContain("_row", names, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    // ---- codes and sanitiser (TF-C17) ----

    [Fact]
    public void EveryCodeHasFixedText()
    {
        foreach (var code in TableReadCodes.All) Assert.False(string.IsNullOrWhiteSpace(TableReadCodes.TextFor(code)), code);
        Assert.Equal(TableReadCodes.All.Count, TableReadCodes.All.Distinct().Count());
    }

    [Fact]
    public void BidiAndControlInSheetName_Stripped()
    {
        string evil = "In" + (char)0x202E + "voice" + (char)0x200B + (char)0x2066 + "s";
        var b = new TestXlsxBuilder();
        b.AddSheet(evil, TestXlsxBuilder.TextSheet(new[] { new[] { "h" } }));
        var msg = T.Fails(T.Domain(b.Build(), T.Opt(sheet: "other")), TableReadCodes.SheetNotFound);
        Assert.Equal("There is no sheet named 'other'. Sheets in this file: Invoices.", msg);
        Assert.DoesNotContain((char)0x202E, msg);
        var r = T.Domain(b.Build());
        Assert.Equal("Invoices", r.File!.Sheet);
    }

    [Fact]
    public void Sanitizer_RemovesControlsBidiZeroWidth_AndCuts_AndRepairsSurrogates()
    {
        Assert.Equal("abc", TableTextSanitizer.Clean("a" + (char)0 + "b" + (char)0x202D + (char)0x200B + "c", 40));
        Assert.Equal("abcd", TableTextSanitizer.Clean("abcdefgh", 4));
        Assert.Equal("a" + (char)0xFFFD, TableTextSanitizer.Clean("a" + (char)0xD83D, 10));
        Assert.Equal("" + (char)0xD83D + (char)0xDE00, TableTextSanitizer.Clean("" + (char)0xD83D + (char)0xDE00, 2));
        Assert.Equal("", TableTextSanitizer.Clean("" + (char)0xD83D + (char)0xDE00, 1));
        Assert.Equal("", TableTextSanitizer.Clean(null, 5));
    }

    [Fact]
    public void ExcerptInMismatch_IsSanitised()
    {
        string cell = "ab" + (char)0x202E + (char)1 + "cd";
        var msg = T.Fails(T.Domain(T.Utf8("n\n" + cell + "\n"), Typed(D("n", TableColumnType.Number))), TableReadCodes.CellTypeMismatch);
        Assert.Equal("Row 2, column n: 'abcd' is not a number.", msg);
    }

    [Fact]
    public void D4Texts_Constants()
    {
        Assert.Equal("The table has more than 500 data rows; this step reads at most 500. Set If more rows to 'Take the first rows', or split the file.",
            TableReadCodes.TooManyRows(500).Message);
        Assert.Equal("The file is 21.4 MB; this step reads files up to 16 MB.", TableReadCodes.TooLarge((long)(21.4 * 1048576)).Message);
        Assert.Equal("This file could not be read as CSV/Excel: a quoted value that starts on row 40 never ends.",
            TableReadCodes.Invalid("a quoted value that starts on row 40 never ends").Message);
    }

    // ---- options parser ----

    [Fact]
    public void Parser_Defaults_AndEveryProperty()
    {
        var empty = TableReadOptionsParser.Parse(new Dictionary<string, string?>());
        Assert.True(empty.IsValid);
        Assert.Equal(new TableReadOptions().HeaderRow, empty.Options.HeaderRow);
        Assert.Equal(500, empty.Options.MaxRows);

        var bag = new Dictionary<string, string?>
        {
            ["Format"] = "XLSX", ["Sheet"] = "Invoices", ["HeaderRow"] = "2", ["Delimiter"] = "Semicolon", ["Encoding"] = "windows-1252",
            ["ColumnTypes"] = "Amount = number\r\nInvoiceDate = date\n\n Qty=integer ", ["DecimalSeparator"] = "comma", ["DateFormat"] = "dd/MM/yyyy",
            ["Columns"] = "Amount\nInvoiceDate\r\n", ["MaxRows"] = "100", ["IfMoreRows"] = "takeFirst", ["OnBadRow"] = "skip", ["SkipEmptyRows"] = "false"
        };
        var p = TableReadOptionsParser.Parse(bag);
        Assert.True(p.IsValid, string.Join("; ", p.Errors));
        var o = p.Options;
        Assert.Equal(TableFormat.Xlsx, o.Format);
        Assert.Equal("Invoices", o.Sheet);
        Assert.Equal(2, o.HeaderRow);
        Assert.Equal(TableDelimiter.Semicolon, o.Delimiter);
        Assert.Equal(TableEncoding.Windows1252, o.Encoding);
        Assert.Equal(new[] { "Amount", "InvoiceDate", "Qty" }, o.ColumnTypes.Select(c => c.Name).ToArray());
        Assert.Equal(new[] { TableColumnType.Number, TableColumnType.Date, TableColumnType.Integer }, o.ColumnTypes.Select(c => c.Type).ToArray());
        Assert.Equal(TableDecimalSeparator.Comma, o.DecimalSeparator);
        Assert.Equal("dd/MM/yyyy", o.DateFormat);
        Assert.Equal(new[] { "Amount", "InvoiceDate" }, o.Columns);
        Assert.Equal(100, o.MaxRows);
        Assert.Equal(TableIfMoreRows.TakeFirst, o.IfMoreRows);
        Assert.Equal(TableOnBadRow.Skip, o.OnBadRow);
        Assert.False(o.SkipEmptyRows);
    }

    [Fact]
    public void Parser_PlainMessages_ForEachBadValue()
    {
        var bag = new Dictionary<string, string?>
        {
            ["Format"] = "pdf", ["HeaderRow"] = "101", ["Delimiter"] = "space", ["Encoding"] = "latin1", ["DecimalSeparator"] = "x", ["DateFormat"] = "dd.MM.yyyy zzz",
            ["MaxRows"] = "501", ["IfMoreRows"] = "x", ["OnBadRow"] = "x", ["SkipEmptyRows"] = "maybe", ["ColumnTypes"] = "Amount = money\nno equals sign"
        };
        var p = TableReadOptionsParser.Parse(bag);
        Assert.False(p.IsValid);
        Assert.Contains("Format must be auto, csv or xlsx.", p.Errors);
        Assert.Contains("Header row must be a whole number from 0 to 100.", p.Errors);
        Assert.Contains("Max rows must be a whole number from 1 to 500.", p.Errors);
        Assert.Contains(p.Errors, e => e.StartsWith("Date format may use only d, M, y, H, h, m, s, f, T and / - . : and spaces"));
        Assert.Contains(p.Errors, e => e.StartsWith("Column type: choose a type for 'Amount'"));
        Assert.Contains(p.Errors, e => e.StartsWith("Column types line 2"));
        Assert.Equal(p.Errors.Count, p.Errors.Distinct().Count());
    }

    [Fact]
    public void Parser_NonNumbers_AndLimits()
    {
        var p = TableReadOptionsParser.Parse(new Dictionary<string, string?> { ["HeaderRow"] = "abc", ["MaxRows"] = "0" });
        Assert.Equal(2, p.Errors.Count);
        var many = string.Join("\n", Enumerable.Range(0, 201).Select(i => "c" + i + " = text"));
        Assert.Contains("Column types has more than 200 lines.", TableReadOptionsParser.Parse(new Dictionary<string, string?> { ["ColumnTypes"] = many }).Errors);
        var cols = string.Join("\n", Enumerable.Range(0, 201).Select(i => "c" + i));
        Assert.Contains("Columns has more than 200 lines.", TableReadOptionsParser.Parse(new Dictionary<string, string?> { ["Columns"] = cols }).Errors);
        Assert.Contains(TableReadOptionsParser.Parse(new Dictionary<string, string?> { ["DateFormat"] = new string('d', 41) }).Errors, e => e.StartsWith("Date format"));
        var dup = TableReadOptionsParser.Parse(new Dictionary<string, string?> { ["ColumnTypes"] = "a = text\na = number" });
        Assert.Contains(dup.Errors, e => e.Contains("more than once"));
    }

    [Fact]
    public void Options_Validate_RejectsBadValues_AndReaderThrowsForInvalidOptions()
    {
        Assert.NotEmpty(new TableReadOptions { MaxRows = 0 }.Validate());
        Assert.NotEmpty(new TableReadOptions { HeaderRow = -1 }.Validate());
        Assert.Throws<ArgumentException>(() => T.Read(T.Utf8("a\n1\n"), new TableReadOptions { MaxRows = 501 }));
    }
}
