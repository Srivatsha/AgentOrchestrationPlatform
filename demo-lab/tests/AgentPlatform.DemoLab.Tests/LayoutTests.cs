// File: LayoutTests.cs. Reading-order tests for the three invoice templates. Phase 2 reads the PDFs through the platform's
// read_document operation (PdfPig), so the extraction order must be deliberate: header, then the line table row by row with
// cells left to right, then totals, then the payment or bank block; and no two words may overlap on the page.
using AgentPlatform.DemoLab.InvoiceGenerator;
using UglyToad.PdfPig.Content;
using Xunit;
using PdfDocument = UglyToad.PdfPig.PdfDocument;

namespace AgentPlatform.DemoLab.Tests;

/// <summary>Layout and extraction-order tests; no database needed.</summary>
public class LayoutTests
{
    /// <summary>Invoice with a long description and very wide numbers, to catch overlapping cells.</summary>
    private static InvoiceDoc StressDoc() => new(
        "V9999", "Sample Vendor GmbH", "12 Test Street", "10115 Berlin", "DE", "DE123456789", "INV-T-0001", new DateTime(2026, 10, 5), new DateTime(2026, 11, 4),
        "PO-100001", "EUR",
        new[]
        {
            new InvoiceLineDoc("IT-2001", "Laptop 14in i7 16GB", 3, 1240.50m, 3721.50m, "Each", 19m),
            new InvoiceLineDoc("IT-2002", "Heavy duty industrial hydraulic press maintenance kit with extended warranty", 12500, 98765.43m, 1234567.89m, "Each", 19m),
            new InvoiceLineDoc("IT-2003", "Cable", 1, 12m, 12m, "Box", 19m),
        }, 1238301.39m, 235277.26m, 1473578.65m, "Net 30", "Test Bank", "DE00 1234 5678 9012 3456 78", null, null);

    /// <summary>The template under test with its total label and quantity cell format.</summary>
    public static IEnumerable<object[]> Templates() => new[]
    {
        new object[] { 0, "TOTAL", true },
        new object[] { 1, "Total due", false },
        new object[] { 2, "TOTAL", false },
    };

    /// <summary>Formats money the way the invoices print it (independent of the generator's own formatter).</summary>
    private static string M(decimal v) => v.ToString("N2", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Formats a quantity the way the invoices print it.</summary>
    private static string Q(decimal v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Opens the single page of a rendered invoice.</summary>
    private static (PdfDocument Pdf, Page Page) Open(int template)
    {
        var pdf = PdfDocument.Open(InvoiceFactory.Templates[template].Render(StressDoc()));
        return (pdf, pdf.GetPage(1));
    }

    /// <summary>Finds token at or after from and returns its index, failing the test when absent.</summary>
    private static int Next(string text, string token, int from)
    {
        var i = text.IndexOf(token, from, StringComparison.Ordinal);
        Assert.True(i >= 0, $"'{token}' not found after index {from}");
        return i;
    }

    /// <summary>Asserts the tokens appear in the given sequence in the text.</summary>
    private static void AssertSequence(string text, IEnumerable<string> tokens)
    {
        var at = 0;
        foreach (var t in tokens) at = Next(text, t, at) + t.Length;
    }

    /// <summary>Expected token sequence: vendor, invoice no, PO, row descriptions in order, totals, then bank block.</summary>
    private static IEnumerable<string> Expected(string totalLabel)
    {
        var d = StressDoc();
        yield return d.VendorName; yield return d.InvoiceNumber; yield return d.PoNumber!;
        foreach (var l in d.Lines) yield return l.Description;
        yield return "Subtotal"; yield return "1,238,301.39"; yield return "Tax"; yield return "235,277.26";
        yield return totalLabel; yield return "1,473,578.65"; yield return "Bank:"; yield return "IBAN:";
    }

    /// <summary>The page text and the PdfPig word order both follow the visual reading order.</summary>
    [Theory]
    [MemberData(nameof(Templates))]
    public void Text_IsInReadingOrder(int template, string totalLabel, bool uomInQty)
    {
        _ = uomInQty;
        var (pdf, page) = Open(template);
        using (pdf)
        {
            AssertSequence(page.Text, Expected(totalLabel));
            AssertSequence(string.Join(" ", page.GetWords().Select(w => w.Text)), Expected(totalLabel).SelectMany(t => t.Split(' ')));
        }
    }

    /// <summary>Words grouped by baseline give one row per line item, in order, each with its cells left to right.</summary>
    [Theory]
    [MemberData(nameof(Templates))]
    public void TableRows_GroupByBaseline_CellsLeftToRight(int template, string totalLabel, bool uomInQty)
    {
        _ = totalLabel;
        var (pdf, page) = Open(template);
        using (pdf)
        {
            var d = StressDoc();
            var words = page.GetWords().ToList();
            var rows = words.GroupBy(w => Math.Round(w.Letters[0].StartBaseLine.Y / 1.5)).OrderByDescending(g => g.Key).ToList(); // top first
            var tableRows = rows.Where(g => g.Any(w => d.Lines.Any(l => l.ItemCode == w.Text))).ToList();
            Assert.Equal(d.Lines.Count, tableRows.Count);
            for (var i = 0; i < d.Lines.Count; i++)
            {
                var l = d.Lines[i];
                var cells = tableRows[i].ToList(); // stream order within the row
                var xs = cells.Select(w => w.BoundingBox.Left).ToList();
                Assert.Equal(xs.OrderBy(x => x), xs); // left to right
                var qty = Q(l.Qty) + (uomInQty ? " " + l.Uom : "");
                Assert.Equal($"{l.ItemCode} {l.Description} {qty} {M(l.UnitPrice)} {M(l.LineTotal)}", string.Join(" ", cells.Select(w => w.Text)));
            }
            // Rows are consecutive in stream order too.
            var order = tableRows.Select(g => words.IndexOf(g.First())).ToList();
            Assert.Equal(order.OrderBy(x => x), order);
        }
    }

    /// <summary>Each row's description, quantity, unit price and line total appear in that sequence in the extracted text.</summary>
    [Theory]
    [MemberData(nameof(Templates))]
    public void TableRows_FieldsAppearInSequence(int template, string totalLabel, bool uomInQty)
    {
        _ = totalLabel; _ = uomInQty;
        var (pdf, page) = Open(template);
        using (pdf)
        {
            var d = StressDoc();
            var tokens = d.Lines.SelectMany(l => new[] { l.ItemCode, l.Description, Q(l.Qty), M(l.UnitPrice), M(l.LineTotal) });
            AssertSequence(page.Text, tokens);
        }
    }

    /// <summary>No two words on a page have intersecting bounding boxes.</summary>
    [Theory]
    [MemberData(nameof(Templates))]
    public void Words_DoNotOverlap(int template, string totalLabel, bool uomInQty)
    {
        _ = totalLabel; _ = uomInQty;
        var (pdf, page) = Open(template);
        using (pdf)
        {
            var words = page.GetWords().ToList();
            const double eps = 0.3;
            for (var i = 0; i < words.Count; i++)
                for (var j = i + 1; j < words.Count; j++)
                {
                    var a = words[i].BoundingBox; var b = words[j].BoundingBox;
                    var overlap = a.Left < b.Right - eps && b.Left < a.Right - eps && a.Bottom < b.Top - eps && b.Bottom < a.Top - eps;
                    Assert.False(overlap, $"'{words[i].Text}' {a} overlaps '{words[j].Text}' {b}");
                }
        }
    }

}
