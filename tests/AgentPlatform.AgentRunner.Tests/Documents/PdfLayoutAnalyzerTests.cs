// File: PdfLayoutAnalyzerTests.cs
// Unit tests of the table heuristic and line builder of the PDF adapter (build-pdf-document-reading), on plain geometry with no PDF: aligned columns become
// a table, right-aligned numbers line up, a skipped cell stays empty, a row that does not line up ends the table, paragraphs are never tables, and odd or
// hostile geometry (no words, NaN and infinite boxes, zero heights, thousands of words, more cells than the cap) never throws.

using AgentPlatform.AgentRunner.Application.Documents;
using AgentPlatform.AgentRunner.Pdf.PdfPig;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Documents;

/// <summary>Tests of <c>PdfLayoutAnalyzer</c>.</summary>
public sealed class PdfLayoutAnalyzerTests
{
    private static readonly PdfExtractionLimits Limits = new DocumentReadingOptions().ToLimits(null, true);

    private static WordBox Word(string text, double left, double centerY, double width = 30, double height = 12) =>
        new(text, left, left + width, centerY, height);

    private static IReadOnlyList<PdfTable> Tables(params WordBox[] words) => PdfLayoutAnalyzer.DetectTables(PdfLayoutAnalyzer.BuildLines(words), Limits);

    /// <summary>Words on the same baseline are one line in left-to-right order; a big gap makes a new cell and renders as a tab.</summary>
    [Fact]
    public void Lines_AreGroupedAndSplitIntoCells()
    {
        var lines = PdfLayoutAnalyzer.BuildLines(new[] { Word("world", 120, 700, 30), Word("Hello", 72, 700, 40), Word("Qty", 300, 700), Word("Next", 72, 680) });

        Assert.Equal(2, lines.Count);
        Assert.Equal("Hello world\tQty\nNext", PdfLayoutAnalyzer.RenderText(lines));
    }

    /// <summary>Left-aligned text columns and right-aligned number columns both line up into one table.</summary>
    [Fact]
    public void AlignedColumns_BecomeATable_WithRightAlignedNumbers()
    {
        var table = Assert.Single(Tables(
            Word("Item", 72, 700), Word("Amount", 400, 700, 50),
            Word("Widget", 72, 680), Word("5.00", 420, 680, 30),
            Word("Gizmo", 72, 660), Word("1,299.99", 392, 660, 58)));

        Assert.Equal(3, table.Rows.Count);
        Assert.Equal(new[] { "Item", "Amount" }, table.Rows[0]);
        Assert.Equal(new[] { "Gizmo", "1,299.99" }, table.Rows[2]);
    }

    /// <summary>A row that skips a column keeps the other cells in their columns and leaves the skipped one empty.</summary>
    [Fact]
    public void SkippedCell_StaysEmpty()
    {
        var table = Assert.Single(Tables(
            Word("A", 72, 700), Word("B", 250, 700), Word("C", 400, 700),
            Word("x", 72, 680), Word("z", 400, 680)));

        Assert.Equal(new[] { "x", string.Empty, "z" }, table.Rows[1]);
    }

    /// <summary>A line that does not line up with the columns ends the table, and a lone row is not a table.</summary>
    [Fact]
    public void MisalignedRow_EndsTheTable()
    {
        var tables = Tables(
            Word("A", 72, 700), Word("B", 250, 700),
            Word("x", 72, 680), Word("y", 250, 680),
            Word("p", 111, 660), Word("q", 333, 660));

        var table = Assert.Single(tables);
        Assert.Equal(2, table.Rows.Count);
        Assert.Empty(Tables(Word("only", 72, 700), Word("one", 300, 700)));
    }

    /// <summary>Running text, one cell per line, is never a table.</summary>
    [Fact]
    public void Paragraph_IsNotATable()
    {
        Assert.Empty(Tables(Word("The", 72, 700, 20), Word("quick", 100, 700, 30), Word("fox", 135, 700, 20), Word("jumps", 72, 685, 30), Word("over", 105, 685, 25)));
    }

    /// <summary>Two tables separated by a plain line are two tables, and a big vertical jump splits one.</summary>
    [Fact]
    public void SeparatedTables_AreSeparate()
    {
        var tables = Tables(
            Word("a", 72, 700), Word("b", 300, 700), Word("c", 72, 685), Word("d", 300, 685),
            Word("A plain line of prose", 72, 665, 120),
            Word("e", 72, 645), Word("f", 300, 645), Word("g", 72, 630), Word("h", 300, 630),
            Word("i", 72, 500), Word("j", 300, 500));

        Assert.Equal(2, tables.Count);
    }

    /// <summary>No words, NaN, infinity, zero heights and negative widths never throw and never produce a table from nothing.</summary>
    [Fact]
    public void HostileGeometry_NeverThrows()
    {
        Assert.Empty(PdfLayoutAnalyzer.BuildLines(Array.Empty<WordBox>()));
        Assert.Empty(Tables());
        var odd = new[]
        {
            new WordBox("nan", double.NaN, double.NaN, double.NaN, double.NaN),
            new WordBox("inf", double.NegativeInfinity, double.PositiveInfinity, double.PositiveInfinity, 12),
            new WordBox("zero", 10, 10, 10, 0),
            new WordBox("neg", 100, 50, 700, -5),
            new WordBox("   ", 1, 2, 3, 4),
            new WordBox(string.Empty, 1, 2, 3, 4),
        };

        var lines = PdfLayoutAnalyzer.BuildLines(odd);
        var exception = Record.Exception(() => PdfLayoutAnalyzer.DetectTables(lines, Limits));

        Assert.Null(exception);
    }

    /// <summary>Caps hold: at most 20 tables per page, 200 rows per table, 30 cells per row, 500 characters per cell.</summary>
    [Fact]
    public void Caps_AreEnforced()
    {
        var manyRows = Enumerable.Range(0, 300).SelectMany(i => new[] { Word("a" + i, 72, 10000 - (i * 14)), Word("b" + i, 300, 10000 - (i * 14)) }).ToArray();
        var rowTables = Tables(manyRows);
        Assert.Equal(200, rowTables[0].Rows.Count);
        Assert.All(rowTables, t => Assert.True(t.Rows.Count <= 200));

        var longCell = new string('x', 900);
        var wide = Assert.Single(Tables(Word(longCell, 72, 700, 400), Word("b", 600, 700), Word("c", 72, 685, 400), Word("d", 600, 685)));
        Assert.Equal(500, wide.Rows[0][0].Length);

        var manyTables = Enumerable.Range(0, 60).SelectMany(t => new[]
        {
            Word("p", 72, 10000 - (t * 100)), Word("q", 300, 10000 - (t * 100)),
            Word("r", 72, 10000 - (t * 100) - 14), Word("s", 300, 10000 - (t * 100) - 14),
        }).ToArray();
        Assert.Equal(20, Tables(manyTables).Count);

        var tooWide = Enumerable.Range(0, 40).SelectMany(c => new[] { Word("h" + c, 20 + (c * 60), 700, 20), Word("v" + c, 20 + (c * 60), 685, 20) }).ToArray();
        Assert.Empty(Tables(tooWide));
    }

    /// <summary>A very large page of words is analysed without error.</summary>
    [Fact]
    public void ThousandsOfWords_AreHandled()
    {
        var words = Enumerable.Range(0, 20000).Select(i => Word("w" + i, 10 + (i % 40 * 14), 780 - (i / 40 * 1.5), 10, 1.2)).ToArray();

        var exception = Record.Exception(() => Tables(words));

        Assert.Null(exception);
    }

    /// <summary>Hebrew and Arabic words, and words with surrogate pairs (emoji, a rare CJK character), are kept intact in the text and in table cells: the analyzer lays out geometry and never splits a character.</summary>
    [Fact]
    public void RightToLeftAndSurrogatePairText_IsKeptIntact()
    {
        const string hebrew = "\u05e9\u05dc\u05d5\u05dd";
        const string arabic = "\u0645\u0631\u062d\u0628\u0627";
        var emoji = char.ConvertFromUtf32(0x1F4B6);
        var rare = char.ConvertFromUtf32(0x20BB7);
        var words = new[]
        {
            Word(hebrew, 72, 700), Word(arabic, 400, 700),
            Word("Price" + emoji, 72, 680), Word(rare + "10", 400, 680),
        };

        var lines = PdfLayoutAnalyzer.BuildLines(words);
        var text = PdfLayoutAnalyzer.RenderText(lines);
        var table = Assert.Single(PdfLayoutAnalyzer.DetectTables(lines, Limits));

        Assert.Equal(hebrew + "\t" + arabic + "\nPrice" + emoji + "\t" + rare + "10", text);
        Assert.Equal(new[] { hebrew, arabic }, table.Rows[0]);
        Assert.Equal(new[] { "Price" + emoji, rare + "10" }, table.Rows[1]);
    }

    /// <summary>Invisible and control characters in a word (zero-width space, bidi override, tag characters, a NUL) are stripped from page text and from table cells; a word that is only such characters disappears.</summary>
    [Fact]
    public void InvisibleCharacters_AreStripped_FromTextAndCells()
    {
        var tag = char.ConvertFromUtf32(0xE0049);
        var words = new[]
        {
            Word("It\u200Bem\u202E", 72, 700), Word("Qty", 300, 700),
            Word("Wid\u0000get" + tag, 72, 680), Word("\u2066\u200B", 200, 680), Word("1\u200D0", 300, 680),
        };

        var lines = PdfLayoutAnalyzer.BuildLines(words);
        var table = Assert.Single(PdfLayoutAnalyzer.DetectTables(lines, Limits));

        Assert.Equal("Item\tQty\nWidget\t10", PdfLayoutAnalyzer.RenderText(lines));
        Assert.Equal(new[] { "Item", "Qty" }, table.Rows[0]);
        Assert.Equal(new[] { "Widget", "10" }, table.Rows[1]);
    }
}
