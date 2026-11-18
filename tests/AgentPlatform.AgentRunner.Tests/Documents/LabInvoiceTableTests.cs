// File: LabInvoiceTableTests.cs
// Table detection on the demo lab's REAL invoice layouts (classic, modern, two-column), build-pdf-document-reading revision 2. FIXTURE CHOICE: option (a) of the
// brief, done by linking the lab's two self-contained generator sources (InvoiceTemplates.cs and PdfWriter.cs) into this test project, so the tests render the
// very PDFs the lab renders and no binary is committed; the demo-lab solution and the repo layout are untouched. The lab's invoice factory needs the ERP
// database (not started here), so the invoice data is synthetic (LabInvoiceFixtures): 20 invoices like one lab run, plus per-layout cases of 2 to 8 lines
// with a long description and a wide number (1,234,567.89).
// Why these tests exist: the invoice line table was found in only 3 of 20 lab invoices because the row-continuation test used the word-box height (6.5 pt for
// 9 pt text) against row pitches of 14 to 20 pt. Asserted here: the line table is found WITH its header row, with the right row and column count and the
// cells in order; the totals stay a separate table; the classic details box keeps its first row; the line table does not merge with the blocks above or below.
// The text goes through the in-process PdfPigTextExtractor (the same code the worker runs).

using AgentPlatform.AgentRunner.Application.Documents;
using AgentPlatform.AgentRunner.Pdf.PdfPig;
using AgentPlatform.DemoLab.InvoiceGenerator;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Documents;

/// <summary>Tests of table detection on the lab invoice layouts.</summary>
public sealed class LabInvoiceTableTests
{
    private static readonly PdfExtractionLimits Limits = new DocumentReadingOptions().ToLimits(null, true);

    private static readonly Dictionary<string, string[]> Headers = new()
    {
        ["classic"] = new[] { "Item", "Description", "Qty", "Unit Price", "Line Total" },
        ["modern"] = new[] { "ITEM", "DESCRIPTION", "QTY", "PRICE", "AMOUNT" },
        ["twocolumn"] = new[] { "Code", "Description", "Qty", "Unit", "Total" },
    };

    private static async Task<IReadOnlyList<PdfTable>> TablesOf(LabInvoice invoice)
    {
        var extractor = new PdfPigTextExtractor();
        var result = await extractor.ExtractAsync(invoice.Pdf, Limits, CancellationToken.None);
        Assert.True(result.IsOk, result.ErrorCode);
        return Assert.Single(result.Pages).Tables;
    }

    /// <summary>The expected cells of one body row for a layout (the classic layout prints the unit of measure after the quantity).</summary>
    private static string[] ExpectedRow(string layout, InvoiceLineDoc l) => new[]
    {
        l.ItemCode, l.Description, layout == "classic" ? Fmt.Q(l.Qty) + " " + l.Uom : Fmt.Q(l.Qty), Fmt.M(l.UnitPrice), Fmt.M(l.LineTotal)
    };

    /// <summary>Asserts the line table of an invoice and returns it; checks it is separate from the totals table.</summary>
    private static async Task<PdfTable> AssertLineTable(LabInvoice invoice)
    {
        var tables = await TablesOf(invoice);
        var header = Headers[invoice.Layout];
        var table = Assert.Single(tables, t => t.Rows[0].SequenceEqual(header));
        Assert.Equal(invoice.Doc.Lines.Count + 1, table.Rows.Count);
        Assert.All(table.Rows, r => Assert.Equal(5, r.Count));
        for (var i = 0; i < invoice.Doc.Lines.Count; i++)
        {
            Assert.Equal(ExpectedRow(invoice.Layout, invoice.Doc.Lines[i]), table.Rows[i + 1]);
        }

        // The totals block is its own table, below, and none of its rows is inside the line table.
        var totals = Assert.Single(tables, t => t.Rows[0][0] == "Subtotal");
        Assert.NotSame(table, totals);
        Assert.DoesNotContain(table.Rows, r => r[0] == "Subtotal" || r[0] == "Tax" || r[0] == "TOTAL" || r[1] == "Subtotal");
        Assert.Equal(Fmt.M(invoice.Doc.Subtotal), totals.Rows[0][^1].Replace("USD ", string.Empty, StringComparison.Ordinal));
        Assert.True(totals.Rows.Count >= 3);
        Assert.True(tables.ToList().IndexOf(table) < tables.ToList().IndexOf(totals));
        return table;
    }

    private static InvoiceDoc WithLines(InvoiceDoc doc, params (string Desc, decimal Qty, decimal Price)[] lines)
    {
        var built = lines.Select((l, i) => new InvoiceLineDoc($"SKU-{7000 + i}", l.Desc, l.Qty, l.Price, Math.Round(l.Qty * l.Price, 2), "EA", 0.08m)).ToList();
        var subtotal = built.Sum(l => l.LineTotal);
        var tax = Math.Round(subtotal * 0.08m, 2);
        return doc with { Lines = built, Subtotal = subtotal, Tax = tax, Total = subtotal + tax };
    }

    /// <summary>One invoice per layout and per line count from 2 to 8, with a long description and a wide number on the first two lines.</summary>
    [Theory]
    [InlineData("classic", 2)]
    [InlineData("classic", 3)]
    [InlineData("classic", 5)]
    [InlineData("classic", 8)]
    [InlineData("modern", 2)]
    [InlineData("modern", 3)]
    [InlineData("modern", 5)]
    [InlineData("modern", 8)]
    [InlineData("twocolumn", 2)]
    [InlineData("twocolumn", 3)]
    [InlineData("twocolumn", 5)]
    [InlineData("twocolumn", 8)]
    public async Task LineTable_IsFound_WithHeader_OnEveryLayout(string layout, int lineCount)
    {
        var rows = new List<(string, decimal, decimal)>
        {
            ("Safety goggles, anti-fog, clear lens, EN166 certified, pack of 12 with carrying case, spare strap included", 3, 1234567.89m),
            ("Hydraulic pump assembly 40mm", 1250, 76543.21m),
        };
        for (var i = 2; i < lineCount; i++)
        {
            rows.Add(("Cable gland PG" + (10 + i), i, 4.25m * i));
        }

        var doc = WithLines(LabInvoiceFixtures.Doc(layout, 7, lineCount), rows.ToArray());
        var table = await AssertLineTable(LabInvoiceFixtures.Render(layout, doc));

        Assert.Equal("1,234,567.89", table.Rows[1][3]);
        Assert.Equal("3,703,703.67", table.Rows[1][4]);
    }

    /// <summary>All 20 invoices of a simulated lab run (layouts rotating, 2 to 8 lines) have their line table found with the header.</summary>
    [Fact]
    public async Task AllTwentyLabInvoices_HaveTheirLineTable()
    {
        var run = LabInvoiceFixtures.Run();
        Assert.Equal(20, run.Count);
        Assert.Equal(3, run.Select(r => r.Layout).Distinct().Count());
        foreach (var invoice in run)
        {
            await AssertLineTable(invoice);
        }
    }

    /// <summary>The classic layout's four-row details box keeps its first row (Invoice No.), although the vendor address sits beside it on other baselines.</summary>
    [Fact]
    public async Task ClassicDetailsBox_KeepsItsFirstRow()
    {
        var invoice = LabInvoiceFixtures.Make("classic", 5, 3);
        var tables = await TablesOf(invoice);

        var box = Assert.Single(tables, t => t.Rows[0][0] == "Invoice No.");
        Assert.Equal(4, box.Rows.Count);
        Assert.Equal(new[] { "Invoice No.", invoice.Doc.InvoiceNumber }, box.Rows[0]);
        Assert.Equal(new[] { "Invoice Date", "2026-10-06" }, box.Rows[1]);
        Assert.Equal("Due Date", box.Rows[2][0]);
        Assert.Equal("PO Number", box.Rows[3][0]);
    }

    /// <summary>The key/value blocks of the other layouts keep all their rows too, and none of them swallows the line table.</summary>
    [Fact]
    public async Task OtherLayouts_KeyValueBlocks_AreCompleteAndSeparate()
    {
        var modern = await TablesOf(LabInvoiceFixtures.Make("modern", 2, 4));
        var billTo = Assert.Single(modern, t => t.Rows[0][0] == "Billed to");
        Assert.Equal(5, billTo.Rows.Count);

        var two = await TablesOf(LabInvoiceFixtures.Make("twocolumn", 3, 4));
        var details = Assert.Single(two, t => t.Rows[0][0] == "Invoice #");
        Assert.Equal(6, details.Rows.Count);
        Assert.Equal("Currency", details.Rows[5][0]);
    }
}
