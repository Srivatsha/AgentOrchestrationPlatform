// File: LabInvoiceFixtures.cs
// Builds lab-style invoices for the table-detection tests. The PDFs are rendered by the demo lab's REAL templates (ClassicTemplate, ModernTemplate and
// TwoColumnTemplate from demo-lab/invoice-generator/InvoiceTemplates.cs, with its own PdfWriter.cs); those two source files are linked into this test
// project (see the csproj), so the tests read the same bytes the lab produces and nothing is committed as a binary fixture. The lab's invoice FACTORY needs
// the ERP database, so the invoice DATA here is synthetic and deterministic: a fixed set of 20 documents (the size of one lab run) spread over the three
// layouts, with 2 to 8 line items, long descriptions (the writer shrinks them to their column) and wide numbers (1,234,567.89).

using AgentPlatform.DemoLab.InvoiceGenerator;

namespace AgentPlatform.AgentRunner.Tests.Documents;

/// <summary>One fixture invoice: the layout name, the rendered PDF and the document that was drawn.</summary>
/// <param name="Layout">classic, modern or twocolumn.</param>
/// <param name="Pdf">The PDF bytes.</param>
/// <param name="Doc">The invoice data.</param>
internal sealed record LabInvoice(string Layout, byte[] Pdf, InvoiceDoc Doc);

/// <summary>Deterministic lab invoices.</summary>
internal static class LabInvoiceFixtures
{
    private static readonly string[] Descriptions =
    {
        "Hydraulic pump assembly 40mm", "Stainless fastener kit M8 (box of 200)", "Industrial bearing 6204-2RS", "Conveyor belt section 2.5m",
        "Safety goggles, anti-fog, clear lens, EN166 certified, pack of 12 with carrying case", "Cable gland PG16", "Thermal paste 30g", "Pressure gauge 0-10 bar, glycerin filled, bottom mount",
    };

    private static readonly decimal[] Prices = { 1234567.89m, 12.50m, 249.99m, 18.00m, 5.75m, 980.10m, 1.99m, 76543.21m };

    /// <summary>The template of a layout name.</summary>
    private static IInvoiceTemplate TemplateFor(string layout) => layout switch
    {
        "classic" => new ClassicTemplate(),
        "modern" => new ModernTemplate(),
        _ => new TwoColumnTemplate()
    };

    /// <summary>Builds one invoice document with the given number of lines.</summary>
    /// <param name="layout">The layout name (decides the invoice-number prefix).</param>
    /// <param name="seq">Sequence number, varies the data.</param>
    /// <param name="lineCount">Number of line items.</param>
    /// <returns>The document.</returns>
    public static InvoiceDoc Doc(string layout, int seq, int lineCount)
    {
        var lines = new List<InvoiceLineDoc>();
        for (var i = 0; i < lineCount; i++)
        {
            var qty = (i + seq) % 3 == 0 ? 2.5m : 3 + (i * 7 + seq) % 40;
            var price = Prices[(i + seq) % Prices.Length];
            lines.Add(new InvoiceLineDoc($"ITM-{1000 + seq * 10 + i}", Descriptions[(i + seq) % Descriptions.Length], qty, price, Math.Round(qty * price, 2), "EA", 0.08m));
        }

        var subtotal = lines.Sum(l => l.LineTotal);
        var tax = Math.Round(subtotal * 0.08m, 2);
        var prefix = layout switch { "classic" => "INV", "modern" => "BIL", _ => "RMT" };
        var date = new DateTime(2026, 10, 1).AddDays(seq);
        return new InvoiceDoc($"V{100 + seq}", $"Vendor {seq} Industrial Supply Ltd", $"{seq + 10} Commerce Road", "Springfield 62701", "US", $"12-345{seq:0000}",
            $"{prefix}-B1-{seq:0000}", date, date.AddDays(30), seq % 4 == 0 ? null : $"PO-{200000 + seq}", "USD", lines, subtotal, tax, subtotal + tax, "Net 30",
            "First National Bank", null, $"{1000000000L + seq}", $"{100000000 + seq}");
    }

    /// <summary>Renders a given document with the lab template of a layout.</summary>
    /// <param name="layout">classic, modern or twocolumn.</param>
    /// <param name="doc">The invoice data.</param>
    /// <returns>The rendered invoice.</returns>
    public static LabInvoice Render(string layout, InvoiceDoc doc) => new(layout, TemplateFor(layout).Render(doc), doc);

    /// <summary>Renders one invoice with the lab template of its layout.</summary>
    /// <param name="layout">classic, modern or twocolumn.</param>
    /// <param name="seq">Sequence number.</param>
    /// <param name="lineCount">Number of line items (2 to 8).</param>
    /// <returns>The rendered invoice.</returns>
    public static LabInvoice Make(string layout, int seq, int lineCount)
    {
        var doc = Doc(layout, seq, lineCount);
        return new LabInvoice(layout, TemplateFor(layout).Render(doc), doc);
    }

    /// <summary>The 20 invoices of one simulated lab run: layouts rotate, line counts cycle through 2 to 8.</summary>
    /// <returns>Twenty invoices.</returns>
    public static IReadOnlyList<LabInvoice> Run()
    {
        var layouts = new[] { "classic", "modern", "twocolumn" };
        return Enumerable.Range(1, 20).Select(n => Make(layouts[(n - 1) % 3], n, 2 + (n * 5) % 7)).ToList();
    }
}
