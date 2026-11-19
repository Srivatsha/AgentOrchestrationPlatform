// File: InvoiceTemplates.cs. The invoice document model and the three vendor layouts (classic bordered table, modern
// minimal with right-aligned totals, compact two-column with a remittance slip). Documents of up to 10 lines are one A4 page;
// longer ones continue on further pages with a "Continued on next page" marker, a repeated table header and "Page n of m".
using System.Globalization;

namespace AgentPlatform.DemoLab.InvoiceGenerator;

/// <summary>One invoice line.</summary>
public sealed record InvoiceLineDoc(string ItemCode, string Description, decimal Qty, decimal UnitPrice, decimal LineTotal, string Uom, decimal TaxRate);

/// <summary>
/// Everything a template needs to print an invoice. Title is the document title (INVOICE or CREDIT NOTE); CreditsInvoice is the
/// number of the earlier invoice a credit note refers to (null for invoices).
/// </summary>
public sealed record InvoiceDoc(string VendorCode, string VendorName, string Address1, string CityLine, string Country, string TaxId,
    string InvoiceNumber, DateTime InvoiceDate, DateTime DueDate, string? PoNumber, string Currency,
    IReadOnlyList<InvoiceLineDoc> Lines, decimal Subtotal, decimal Tax, decimal Total, string PaymentTerms,
    string BankName, string? Iban, string? AccountNumber, string? RoutingNumber,
    string Title = "INVOICE", string? CreditsInvoice = null);

/// <summary>A layout that renders an invoice to PDF bytes.</summary>
public interface IInvoiceTemplate
{
    /// <summary>Template name recorded in the manifest.</summary>
    string Name { get; }
    /// <summary>Renders the invoice to a PDF (one page, or several when the invoice has more than 10 lines).</summary>
    byte[] Render(InvoiceDoc doc);
}

/// <summary>Shared formatting and the fixed bill-to party.</summary>
internal static class Fmt
{
    /// <summary>Bill-to lines (the lab's fictional buyer).</summary>
    public static readonly string[] BillTo = { "Northwind Demo Holdings Inc.", "Accounts Payable", "500 Corporate Plaza, Suite 1200", "Boston, MA 02110, US" };

    /// <summary>Lines on the first page of a long invoice; documents with this many lines or fewer stay on one page.</summary>
    public const int FirstPageRows = 10;

    /// <summary>Lines on every page after the first of a long invoice.</summary>
    public const int LaterPageRows = 14;

    /// <summary>Formats money with thousands separators and two decimals, culture invariant.</summary>
    public static string M(decimal v) => v.ToString("N2", CultureInfo.InvariantCulture);

    /// <summary>Formats a quantity without trailing zeros.</summary>
    public static string Q(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Returns the bank lines of an invoice (IBAN or account plus routing).</summary>
    public static IEnumerable<string> Bank(InvoiceDoc d)
    {
        yield return "Bank: " + d.BankName;
        if (d.Iban is not null) yield return "IBAN: " + d.Iban;
        if (d.AccountNumber is not null) yield return "Account: " + d.AccountNumber;
        if (d.RoutingNumber is not null) yield return "Routing: " + d.RoutingNumber;
    }

    /// <summary>The credit note reference line ("CREDIT NOTE - credits invoice X"), or null for ordinary invoices.</summary>
    public static string? CreditLine(InvoiceDoc d) => d.CreditsInvoice is null ? null : "CREDIT NOTE - credits invoice " + d.CreditsInvoice;

    /// <summary>
    /// Splits the lines into pages: everything on one page up to 10 lines, otherwise 10 on the first page and 14 on each later page.
    /// </summary>
    public static List<List<InvoiceLineDoc>> Pages(IReadOnlyList<InvoiceLineDoc> lines)
    {
        var pages = new List<List<InvoiceLineDoc>>();
        if (lines.Count <= FirstPageRows) { pages.Add(lines.ToList()); return pages; }
        pages.Add(lines.Take(FirstPageRows).ToList());
        for (var i = FirstPageRows; i < lines.Count; i += LaterPageRows) pages.Add(lines.Skip(i).Take(LaterPageRows).ToList());
        return pages;
    }

    /// <summary>
    /// Draws what continuation pages and long invoices carry: on later pages a small vendor and document header with
    /// "Line items (continued)", and on every page of a long invoice "Page n of m" at the foot.
    /// Steps: nothing for single-page invoices; page numbers for all pages of long ones; the continuation header for pages after the first.
    /// </summary>
    public static void PageFurniture(PdfPage p, InvoiceDoc d, int pageIndex, int pageCount)
    {
        if (pageCount == 1) return;
        if (pageIndex > 0)
        {
            p.Text(40, 60, 12, PdfFont.Bold, d.VendorName, maxWidth: 360);
            p.Text(555, 60, 12, PdfFont.Bold, d.Title + " " + d.InvoiceNumber, Align.Right, maxWidth: 190);
            p.Text(40, 100, 9, PdfFont.Bold, "Line items (continued)");
        }
        p.Text(297, 826, 8, PdfFont.Regular, $"Page {pageIndex + 1} of {pageCount}", Align.Center);
    }

    /// <summary>Draws the end-of-page marker on a page that is not the last.</summary>
    public static void ContinuedMarker(PdfPage p, double y) => p.Text(555, y, 9, PdfFont.Bold, "Continued on next page", Align.Right);
}

/// <summary>Template 1: classic layout with bordered boxes and a fully gridded line table.</summary>
public sealed class ClassicTemplate : IInvoiceTemplate
{
    /// <inheritdoc />
    public string Name => "classic";

    /// <summary>
    /// Draws the classic layout.
    /// Steps: first page has vendor block top-left, the title and a boxed meta table top-right, bill-to box, optional credit note
    /// line; then per page a gridded line table with shaded header (repeated on every page) and a "Continued" marker when more
    /// pages follow; the last page adds boxed totals, payment terms and bank details.
    /// </summary>
    public byte[] Render(InvoiceDoc d)
    {
        var pdf = new PdfDocument();
        var chunks = Fmt.Pages(d.Lines);
        PdfPage p = null!;
        var bottom = 0.0;
        for (var pg = 0; pg < chunks.Count; pg++)
        {
            p = pdf.AddPage();
            double top;
            if (pg == 0)
            {
                p.Text(40, 60, 18, PdfFont.Bold, d.VendorName);
                p.Text(40, 78, 9, PdfFont.Regular, d.Address1);
                p.Text(40, 90, 9, PdfFont.Regular, d.CityLine + ", " + d.Country);
                p.Text(40, 102, 9, PdfFont.Regular, "Tax ID: " + d.TaxId);
                p.Text(555, 60, 24, PdfFont.Bold, d.Title, Align.Right);
                var meta = new List<(string, string)> { ("Invoice No.", d.InvoiceNumber), ("Invoice Date", d.InvoiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    ("Due Date", d.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("PO Number", d.PoNumber ?? "-") };
                p.Rect(340, 75, 215, meta.Count * 16 + 6);
                for (var i = 0; i < meta.Count; i++)
                {
                    p.Text(348, 90 + i * 16, 9, PdfFont.Bold, meta[i].Item1);
                    p.Text(548, 90 + i * 16, 9, PdfFont.Regular, meta[i].Item2, Align.Right);
                }
                if (Fmt.CreditLine(d) is { } credit) p.Text(40, 135, 10, PdfFont.Bold, credit);
                p.Rect(40, 160, 250, 70); p.Text(48, 175, 9, PdfFont.Bold, "BILL TO");
                for (var i = 0; i < Fmt.BillTo.Length; i++) p.Text(48, 189 + i * 11, 9, PdfFont.Regular, Fmt.BillTo[i]);
                top = 260;
            }
            else top = 130;
            Fmt.PageFurniture(p, d, pg, chunks.Count);

            double[] cols = { 40, 110, 310, 360, 440, 555 };
            var rows = chunks[pg];
            p.FillRect(40, top, 515, 20, 0.85);
            var heads = new[] { "Item", "Description", "Qty", "Unit Price", "Line Total" };
            for (var c = 0; c < heads.Length; c++) p.Text(c < 2 ? cols[c] + 4 : cols[c + 1] - 4, top + 14, 9, PdfFont.Bold, heads[c], c < 2 ? Align.Left : Align.Right);
            for (var i = 0; i < rows.Count; i++)
            {
                var y = top + 20 + i * 20; var l = rows[i];
                // One Tj per cell, each shrunk to its column so no cell can touch its neighbour.
                p.Text(cols[0] + 4, y + 14, 9, PdfFont.Regular, l.ItemCode, maxWidth: cols[1] - cols[0] - 8);
                p.Text(cols[1] + 4, y + 14, 9, PdfFont.Regular, l.Description, maxWidth: cols[2] - cols[1] - 8);
                p.Text(cols[3] - 4, y + 14, 9, PdfFont.Regular, Fmt.Q(l.Qty) + " " + l.Uom, Align.Right, maxWidth: cols[3] - cols[2] - 8);
                p.Text(cols[4] - 4, y + 14, 9, PdfFont.Regular, Fmt.M(l.UnitPrice), Align.Right, maxWidth: cols[4] - cols[3] - 8);
                p.Text(cols[5] - 4, y + 14, 9, PdfFont.Regular, Fmt.M(l.LineTotal), Align.Right, maxWidth: cols[5] - cols[4] - 8);
            }
            bottom = top + 20 + rows.Count * 20;
            for (var r = 0; r <= rows.Count + 1; r++) p.Line(40, top + r * 20, 555, top + r * 20);
            foreach (var x in cols) p.Line(x, top, x, bottom);
            if (pg < chunks.Count - 1) Fmt.ContinuedMarker(p, bottom + 18);
        }

        var ty = bottom + 20;
        p.Rect(340, ty, 215, 66);
        p.Text(348, ty + 16, 9, PdfFont.Regular, "Subtotal"); p.Text(548, ty + 16, 9, PdfFont.Regular, d.Currency + " " + Fmt.M(d.Subtotal), Align.Right);
        p.Text(348, ty + 32, 9, PdfFont.Regular, "Tax"); p.Text(548, ty + 32, 9, PdfFont.Regular, d.Currency + " " + Fmt.M(d.Tax), Align.Right);
        p.Text(348, ty + 54, 11, PdfFont.Bold, "TOTAL"); p.Text(548, ty + 54, 11, PdfFont.Bold, d.Currency + " " + Fmt.M(d.Total), Align.Right);

        // Payment block sits below the totals box so it is read after the totals.
        p.Text(40, ty + 90, 9, PdfFont.Bold, "Payment Terms: " + d.PaymentTerms);
        var by = ty + 106;
        foreach (var line in Fmt.Bank(d)) { p.Text(40, by, 9, PdfFont.Regular, line); by += 12; }
        return pdf.Save();
    }
}

/// <summary>Template 2: modern minimal layout with thin rules and right-aligned totals.</summary>
public sealed class ModernTemplate : IInvoiceTemplate
{
    /// <inheritdoc />
    public string Name => "modern";

    /// <summary>
    /// Draws the modern layout.
    /// Steps: first page has the large grey vendor name, small meta lines on the right, bill-to and an optional credit note line;
    /// per page a borderless table with one rule under the (repeated) header and a "Continued" marker when more pages follow; the
    /// last page adds the right-aligned totals column and the footer with payment terms and bank details.
    /// </summary>
    public byte[] Render(InvoiceDoc d)
    {
        var pdf = new PdfDocument();
        var chunks = Fmt.Pages(d.Lines);
        PdfPage p = null!;
        var ty = 0.0;
        for (var pg = 0; pg < chunks.Count; pg++)
        {
            p = pdf.AddPage();
            double top;
            if (pg == 0)
            {
                p.Text(40, 70, 26, PdfFont.Bold, d.VendorName, gray: 0.25, maxWidth: 515);
                p.Text(40, 90, 9, PdfFont.Regular, d.Address1 + " - " + d.CityLine + ", " + d.Country, gray: 0.35);
                p.Text(40, 102, 9, PdfFont.Regular, "Tax ID " + d.TaxId, gray: 0.35);
                p.Line(40, 118, 555, 118, 1.5, 0.25);
                if (Fmt.CreditLine(d) is { } credit) p.Text(40, 136, 10, PdfFont.Bold, credit);

                // Left bill-to lines and right invoice details share the same baselines (150, 164, 178, 192, 206), so each
                // row reads left block then right block instead of interleaving at slightly different heights.
                p.Text(40, 150, 9, PdfFont.Bold, "Billed to", gray: 0.4);
                for (var i = 0; i < Fmt.BillTo.Length; i++) p.Text(40, 164 + i * 14, 10, PdfFont.Regular, Fmt.BillTo[i]);
                p.Text(555, 150, 9, PdfFont.Bold, d.Title == "INVOICE" ? "Invoice" : "Credit note", Align.Right, 0.4);
                p.Text(555, 164, 14, PdfFont.Bold, d.InvoiceNumber, Align.Right);
                p.Text(555, 178, 9, PdfFont.Regular, "Issued " + d.InvoiceDate.ToString("dd MMM yyyy", CultureInfo.InvariantCulture), Align.Right);
                p.Text(555, 192, 9, PdfFont.Regular, "Due " + d.DueDate.ToString("dd MMM yyyy", CultureInfo.InvariantCulture), Align.Right);
                p.Text(555, 206, 9, PdfFont.Regular, "Purchase order " + (d.PoNumber ?? "n/a"), Align.Right);
                top = 250;
            }
            else top = 130;
            Fmt.PageFurniture(p, d, pg, chunks.Count);

            var rows = chunks[pg];
            p.Text(40, top, 8, PdfFont.Bold, "ITEM", gray: 0.4); p.Text(120, top, 8, PdfFont.Bold, "DESCRIPTION", gray: 0.4);
            p.Text(380, top, 8, PdfFont.Bold, "QTY", Align.Right, 0.4); p.Text(460, top, 8, PdfFont.Bold, "PRICE", Align.Right, 0.4);
            p.Text(555, top, 8, PdfFont.Bold, "AMOUNT", Align.Right, 0.4);
            p.Line(40, top + 6, 555, top + 6, 0.5, 0.5);
            for (var i = 0; i < rows.Count; i++)
            {
                // One Tj per cell; cells are shrunk to their column (item 40-110, description 120-315, qty 330-380,
                // price 390-460, amount 475-555) so a long description or wide number cannot touch its neighbour.
                var y = top + 26 + i * 20; var l = rows[i];
                p.Text(40, y, 9, PdfFont.Regular, l.ItemCode, maxWidth: 70); p.Text(120, y, 9, PdfFont.Regular, l.Description, maxWidth: 195);
                p.Text(380, y, 9, PdfFont.Regular, Fmt.Q(l.Qty), Align.Right, maxWidth: 50); p.Text(460, y, 9, PdfFont.Regular, Fmt.M(l.UnitPrice), Align.Right, maxWidth: 70);
                p.Text(555, y, 9, PdfFont.Regular, Fmt.M(l.LineTotal), Align.Right, maxWidth: 80);
            }
            ty = top + 26 + rows.Count * 20 + 10;
            if (pg < chunks.Count - 1) Fmt.ContinuedMarker(p, ty);
        }
        p.Line(340, ty - 12, 555, ty - 12, 0.5, 0.5);
        p.Text(460, ty, 9, PdfFont.Regular, "Subtotal", Align.Right); p.Text(555, ty, 9, PdfFont.Regular, Fmt.M(d.Subtotal), Align.Right, maxWidth: 80);
        p.Text(460, ty + 14, 9, PdfFont.Regular, "Tax", Align.Right); p.Text(555, ty + 14, 9, PdfFont.Regular, Fmt.M(d.Tax), Align.Right, maxWidth: 80);
        p.Text(460, ty + 34, 12, PdfFont.Bold, "Total due " + d.Currency, Align.Right, maxWidth: 100); p.Text(555, ty + 34, 12, PdfFont.Bold, Fmt.M(d.Total), Align.Right, maxWidth: 80);

        p.Line(40, 740, 555, 740, 0.5, 0.5);
        p.Text(40, 756, 8, PdfFont.Regular, "Payment terms: " + d.PaymentTerms, gray: 0.3);
        var by = 768;
        foreach (var line in Fmt.Bank(d)) { p.Text(40, by, 8, PdfFont.Regular, line, gray: 0.3); by += 11; }
        return pdf.Save();
    }
}

/// <summary>Template 3: compact two-column layout with a detachable remittance slip at the bottom.</summary>
public sealed class TwoColumnTemplate : IInvoiceTemplate
{
    /// <inheritdoc />
    public string Name => "twocolumn";

    /// <summary>
    /// Draws the compact layout.
    /// Steps: first page has left column vendor and bill-to, right column invoice details, an optional credit note line; per page a
    /// compact monospaced-number table (header repeated) with a "Continued" marker when more pages follow; the last page adds totals,
    /// then a dashed cut line and a remittance slip repeating invoice number, amount and bank details.
    /// Reading order: the PDF writer emits text row by row (top to bottom, left to right), so the FROM/TO block on the left
    /// and the invoice details on the right interleave per row; the line table is always one row at a time; totals follow
    /// the table, and the remittance slip (with the bank details) comes last.
    /// </summary>
    public byte[] Render(InvoiceDoc d)
    {
        var pdf = new PdfDocument();
        var chunks = Fmt.Pages(d.Lines);
        PdfPage p = null!;
        var ty = 0.0;
        for (var pg = 0; pg < chunks.Count; pg++)
        {
            p = pdf.AddPage();
            double top;
            if (pg == 0)
            {
                p.FillRect(40, 40, 515, 26, 0.2);
                p.Text(48, 58, 14, PdfFont.Bold, d.VendorName, gray: 1);
                if (Fmt.CreditLine(d) is { } credit) p.Text(40, 78, 9, PdfFont.Bold, credit);
                p.Text(40, 90, 8, PdfFont.Bold, "FROM"); p.Text(40, 102, 8, PdfFont.Regular, d.Address1);
                p.Text(40, 112, 8, PdfFont.Regular, d.CityLine + ", " + d.Country); p.Text(40, 122, 8, PdfFont.Regular, "Tax ID: " + d.TaxId);
                p.Text(40, 144, 8, PdfFont.Bold, "TO");
                for (var i = 0; i < Fmt.BillTo.Length; i++) p.Text(40, 156 + i * 10, 8, PdfFont.Regular, Fmt.BillTo[i]);

                var heads = new[] { (d.Title == "INVOICE" ? "Invoice #" : "Credit note #", d.InvoiceNumber), ("Date", d.InvoiceDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture)),
                    ("Due", d.DueDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture)), ("PO #", d.PoNumber ?? "none"), ("Terms", d.PaymentTerms), ("Currency", d.Currency) };
                for (var i = 0; i < heads.Length; i++)
                {
                    p.Text(330, 90 + i * 14, 8, PdfFont.Bold, heads[i].Item1); p.Text(555, 90 + i * 14, 9, PdfFont.Regular, heads[i].Item2, Align.Right);
                }
                top = 215;
            }
            else top = 130;
            Fmt.PageFurniture(p, d, pg, chunks.Count);

            var rows = chunks[pg];
            p.Line(40, top, 555, top, 1); p.Line(40, top + 14, 555, top + 14, 0.5);
            p.Text(40, top + 10, 8, PdfFont.Bold, "Code"); p.Text(110, top + 10, 8, PdfFont.Bold, "Description"); p.Text(370, top + 10, 8, PdfFont.Bold, "Qty", Align.Right);
            p.Text(450, top + 10, 8, PdfFont.Bold, "Unit", Align.Right); p.Text(555, top + 10, 8, PdfFont.Bold, "Total", Align.Right);
            for (var i = 0; i < rows.Count; i++)
            {
                var y = top + 28 + i * 14; var l = rows[i];
                // One Tj per cell, shrunk to its column (code 40-102, description 110-325, qty 330-370, unit 380-450, total 475-555).
                p.Text(40, y, 8, PdfFont.Mono, l.ItemCode, maxWidth: 62); p.Text(110, y, 8, PdfFont.Regular, l.Description, maxWidth: 215);
                p.Text(370, y, 8, PdfFont.Mono, Fmt.Q(l.Qty), Align.Right, maxWidth: 40); p.Text(450, y, 8, PdfFont.Mono, Fmt.M(l.UnitPrice), Align.Right, maxWidth: 70);
                p.Text(555, y, 8, PdfFont.Mono, Fmt.M(l.LineTotal), Align.Right, maxWidth: 80);
            }
            ty = top + 28 + rows.Count * 14 + 8;
            if (pg < chunks.Count - 1) Fmt.ContinuedMarker(p, ty + 4);
        }
        p.Line(40, ty - 10, 555, ty - 10, 0.5);
        p.Text(450, ty, 8, PdfFont.Regular, "Subtotal", Align.Right); p.Text(555, ty, 8, PdfFont.Mono, Fmt.M(d.Subtotal), Align.Right, maxWidth: 80);
        p.Text(450, ty + 11, 8, PdfFont.Regular, "Tax", Align.Right); p.Text(555, ty + 11, 8, PdfFont.Mono, Fmt.M(d.Tax), Align.Right, maxWidth: 80);
        p.Text(450, ty + 26, 10, PdfFont.Bold, "TOTAL", Align.Right); p.Text(555, ty + 26, 10, PdfFont.Bold, Fmt.M(d.Total), Align.Right, maxWidth: 80);

        p.Line(40, 600, 555, 600, 0.7, 0.3, dashed: true);
        p.Text(40, 614, 8, PdfFont.Regular, "Remittance slip - detach and return with payment", gray: 0.4);
        p.Text(40, 640, 9, PdfFont.Bold, "Payee: " + d.VendorName);
        p.Text(40, 654, 9, PdfFont.Regular, (d.Title == "INVOICE" ? "Invoice " : "Credit note ") + d.InvoiceNumber + "   PO " + (d.PoNumber ?? "none"));
        p.Text(40, 668, 10, PdfFont.Bold, "Amount due: " + d.Currency + " " + Fmt.M(d.Total));
        var by = 686;
        foreach (var line in Fmt.Bank(d)) { p.Text(40, by, 8, PdfFont.Regular, line); by += 11; }
        return pdf.Save();
    }
}
