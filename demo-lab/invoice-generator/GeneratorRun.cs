// File: GeneratorRun.cs. Writes generated invoices as PDFs plus manifest.json (the expected outcome per invoice).
using System.Text.Json;

namespace AgentPlatform.DemoLab.InvoiceGenerator;

/// <summary>One manifest line.</summary>
public sealed record ManifestLine(string ItemCode, string Description, decimal Qty, decimal UnitPrice, decimal LineTotal);

/// <summary>One manifest entry describing a generated PDF and what an AP check should conclude.</summary>
public sealed record ManifestEntry(string File, string VendorCode, string VendorName, string InvoiceNumber, string? PoNumber, string InvoiceDate,
    string Currency, decimal Subtotal, decimal Tax, decimal Total, string CaseType, string ExpectedOutcome, string[] ExpectedReasons,
    string Template, string Batch, IReadOnlyList<ManifestLine> Lines,
    string? Variant = null, bool HasTextLayer = true, string? CreditsInvoice = null, int PageCount = 1)
{
    /// <summary>Convenience for tests: the case type as recorded.</summary>
    internal string Kind => CaseType;
}

/// <summary>Generation entry point shared by the CLI and tests.</summary>
public static class GeneratorRun
{
    /// <summary>JSON options for the manifest: camelCase, indented.</summary>
    public static readonly JsonSerializerOptions ManifestJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>
    /// Generates and writes everything.
    /// Steps: create the output folder; plan invoices; render each with its vendor's template and write the PDF (an
    /// existing file with the same name is overwritten); write manifest.json listing every entry.
    /// </summary>
    public static async Task<List<ManifestEntry>> WriteAsync(ErpSnapshot erp, int count, int seed, Dictionary<string, int> mix, string batch, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var entries = new List<ManifestEntry>();
        foreach (var g in InvoiceFactory.Create(erp, count, seed, mix, batch))
        {
            var template = InvoiceFactory.AllTemplates.First(t => t.Name == g.TemplateName);
            await File.WriteAllBytesAsync(Path.Combine(outDir, g.FileName), template.Render(g.Doc));
            var d = g.Doc;
            entries.Add(new ManifestEntry(g.FileName, d.VendorCode, d.VendorName, d.InvoiceNumber, d.PoNumber, d.InvoiceDate.ToString("yyyy-MM-dd"), d.Currency,
                d.Subtotal, d.Tax, d.Total, g.CaseType, g.ExpectedOutcome, g.ExpectedReasons, g.TemplateName, batch,
                d.Lines.Select(l => new ManifestLine(l.ItemCode, l.Description, l.Qty, l.UnitPrice, l.LineTotal)).ToList(),
                g.Variant, g.HasTextLayer, d.CreditsInvoice, g.HasTextLayer ? Fmt.Pages(d.Lines).Count : 1));
        }
        await File.WriteAllTextAsync(Path.Combine(outDir, "manifest.json"), JsonSerializer.Serialize(entries, ManifestJson));
        return entries;
    }
}
