// File: GeneratorTests.cs. Tests of the invoice generator: every template and case type renders a PDF that PdfPig can read
// back, the manifest matches the PDFs and the requested mix, and each case type really has the ERP relationship it claims.
using System.Text.Json;
using AgentPlatform.DemoLab.InvoiceGenerator;
using UglyToad.PdfPig;
using Xunit;
using PdfDocument = UglyToad.PdfPig.PdfDocument;

namespace AgentPlatform.DemoLab.Tests;

/// <summary>Invoice generator tests.</summary>
[Collection("sql")]
public class GeneratorTests
{
    private readonly SqlFixture _sql;

    /// <summary>Receives the shared fixture.</summary>
    public GeneratorTests(SqlFixture sql) => _sql = sql;

    /// <summary>Extracts all text of a PDF with PdfPig.</summary>
    internal static string TextOf(string path)
    {
        using var pdf = PdfDocument.Open(path);
        return string.Concat(pdf.GetPages().Select(p => p.Text));
    }

    /// <summary>Extracts text from PDF bytes.</summary>
    internal static string TextOf(byte[] bytes)
    {
        using var pdf = PdfDocument.Open(bytes);
        return string.Concat(pdf.GetPages().Select(p => p.Text));
    }

    /// <summary>Creates a new empty temp folder for a test.</summary>
    private static string TempDir() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "demolab-" + Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>A synthetic document used to prove each template renders without any database.</summary>
    internal static InvoiceDoc SampleDoc(string number = "INV-T-0001", string? po = "PO-100001", bool iban = true) => new(
        "V9999", "Sample Vendor GmbH", "12 Test Street", "10115 Berlin", "DE", "DE123456789", number, new DateTime(2026, 10, 5), new DateTime(2026, 11, 4), po, "EUR",
        new[]
        {
            new InvoiceLineDoc("IT-2001", "Laptop 14in i7 16GB", 3, 1240.50m, 3721.50m, "Each", 19m),
            new InvoiceLineDoc("IT-2004", "Wireless Keyboard and Mouse", 10, 45.10m, 451.00m, "Each", 19m),
        }, 4172.50m, 792.78m, 4965.28m, "Net 30", "Test Bank", iban ? "DE00 1234 5678 9012 3456 78" : null, iban ? null : "1234567890", iban ? null : "123456789");

    /// <summary>Every template renders a PDF whose extracted text holds the key fields.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void EachTemplate_RendersReadablePdf(int index)
    {
        var template = InvoiceFactory.Templates[index];
        var doc = SampleDoc();
        var bytes = template.Render(doc);
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(bytes, 0, 5));
        var text = TextOf(bytes);
        foreach (var expected in new[] { doc.InvoiceNumber, doc.VendorName, "PO-100001", "4,965.28", "Laptop 14in i7 16GB", "Net 30", "DE123456789" })
            Assert.Contains(expected, text);
        Assert.Contains("DE00 1234 5678 9012 3456 78", text);
    }

    /// <summary>The three templates are visibly different layouts (different drawing output).</summary>
    [Fact]
    public void Templates_AreDistinct()
    {
        var outputs = InvoiceFactory.Templates.Select(t => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(t.Render(SampleDoc())))).Distinct();
        Assert.Equal(3, outputs.Count());
    }

    /// <summary>Mix parsing rejects bad input and planning sums to the requested count.</summary>
    [Fact]
    public void Mix_IsParsedAndPlanned()
    {
        Assert.Throws<ArgumentException>(() => InvoiceFactory.ParseMix("clean=abc"));
        Assert.Throws<ArgumentException>(() => InvoiceFactory.ParseMix("nonsense=5"));
        var plan = InvoiceFactory.Plan(20, InvoiceFactory.ParseMix(InvoiceFactory.LegacyMix), new Random(1));
        Assert.Equal(20, plan.Count);
        Assert.Equal(10, plan.Count(p => p == "clean"));
        Assert.All(InvoiceFactory.LegacyCaseTypes, c => Assert.Contains(c, plan));
        var custom = InvoiceFactory.Plan(7, InvoiceFactory.ParseMix("clean=1,duplicate=1"), new Random(1));
        Assert.Equal(7, custom.Count);
    }

    /// <summary>Generates 100 invoices and checks PDFs, manifest, mix, templates and the ERP relationship of every case.</summary>
    [SkippableFact]
    public async Task Generate_ProducesPdfsManifestAndCorrectCases()
    {
        Skip.IfNot(_sql.Available, _sql.SkipReason);
        var erp = await ErpSnapshot.LoadAsync(_sql.ConnectionString);
        var dir = TempDir();
        try
        {
            var entries = await GeneratorRun.WriteAsync(erp, 100, 11, InvoiceFactory.ParseMix(InvoiceFactory.LegacyMix), "T1", dir);
            var manifest = JsonSerializer.Deserialize<List<ManifestEntry>>(File.ReadAllText(Path.Combine(dir, "manifest.json")), GeneratorRun.ManifestJson)!;
            Assert.Equal(100, manifest.Count);
            Assert.Equal(entries.Select(e => e.File), manifest.Select(e => e.File));

            // Phase 1 mix (LegacyMix): 50/12/10/10/10/8 of 100.
            var counts = manifest.GroupBy(m => m.CaseType).ToDictionary(g => g.Key, g => g.Count());
            Assert.Equal(new Dictionary<string, int> { ["clean"] = 50, ["price_mismatch"] = 12, ["quantity_mismatch"] = 10, ["missing_po"] = 10, ["duplicate"] = 10, ["unknown_vendor"] = 8 },
                counts);
            Assert.Equal(3, manifest.Select(m => m.Template).Distinct().Count());
            Assert.Equal(manifest.Count, manifest.Select(m => m.File).Distinct().Count());

            var vendors = erp.Vendors.ToDictionary(v => v.Code);
            var pos = erp.PurchaseOrders.ToDictionary(p => p.PoNumber);
            foreach (var m in manifest)
            {
                // PDF opens and the text carries the key fields.
                var path = Path.Combine(dir, m.File);
                Assert.True(File.Exists(path));
                Assert.Equal("%PDF-", File.ReadAllText(path)[..5]);
                var text = TextOf(path);
                Assert.Contains(m.InvoiceNumber, text);
                Assert.Contains(m.VendorName, text);
                Assert.Contains(m.Total.ToString("N2", System.Globalization.CultureInfo.InvariantCulture), text);
                Assert.Contains(m.Lines[0].Description, text);
                if (m.PoNumber is not null) Assert.Contains(m.PoNumber, text);
                Assert.Equal(m.CaseType == "clean" ? "auto_approve" : "exception", m.ExpectedOutcome);
                Assert.Equal(m.Subtotal + m.Tax, m.Total);
                Assert.Equal(m.Lines.Sum(l => l.LineTotal), m.Subtotal);

                switch (m.CaseType)
                {
                    case "clean":
                    case "price_mismatch":
                    case "quantity_mismatch":
                        var po = pos[m.PoNumber!];
                        Assert.Equal(m.VendorCode, po.VendorCode);
                        Assert.False(vendors[m.VendorCode].Blocked);
                        var diffs = m.Lines.Select(l => (Billed: l, Po: po.Lines.First(x => x.ItemCode == l.ItemCode))).ToList();
                        if (m.CaseType == "clean") Assert.All(diffs, d => { Assert.Equal(d.Po.UnitPrice, d.Billed.UnitPrice); Assert.True(d.Billed.Qty <= d.Po.Received); });
                        if (m.CaseType == "price_mismatch")
                        {
                            Assert.Single(diffs, d => d.Billed.UnitPrice > d.Po.UnitPrice * 1.05m);
                            Assert.Equal(new[] { "PRICE_MISMATCH" }, m.ExpectedReasons);
                        }
                        if (m.CaseType == "quantity_mismatch")
                        {
                            Assert.Single(diffs, d => d.Billed.Qty > d.Po.Received);
                            Assert.Equal(new[] { "QTY_EXCEEDS_RECEIVED" }, m.ExpectedReasons);
                        }
                        break;
                    case "missing_po":
                        Assert.True(m.PoNumber is null || !pos.ContainsKey(m.PoNumber));
                        Assert.Equal(new[] { "PO_NOT_FOUND" }, m.ExpectedReasons);
                        break;
                    case "duplicate":
                        Assert.Contains(erp.Invoices, i => i.VendorCode == m.VendorCode && i.Number == m.InvoiceNumber);
                        Assert.Equal(new[] { "DUPLICATE_INVOICE" }, m.ExpectedReasons);
                        break;
                    case "unknown_vendor":
                        Assert.DoesNotContain(erp.Vendors, v => v.Code == m.VendorCode || v.Name == m.VendorName);
                        Assert.Equal(new[] { "VENDOR_NOT_FOUND" }, m.ExpectedReasons);
                        break;
                }
                if (m.CaseType != "duplicate") Assert.DoesNotContain(erp.Invoices, i => i.VendorCode == m.VendorCode && i.Number == m.InvoiceNumber);
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>The same seed and batch give identical files; a new batch gives unique invoice numbers (except duplicates).</summary>
    [SkippableFact]
    public async Task Generate_IsDeterministic_AndBatchesDoNotCollide()
    {
        Skip.IfNot(_sql.Available, _sql.SkipReason);
        var erp = await ErpSnapshot.LoadAsync(_sql.ConnectionString);
        var mix = InvoiceFactory.ParseMix(InvoiceFactory.DefaultMix);
        string a = TempDir(), b = TempDir(), c = TempDir();
        try
        {
            await GeneratorRun.WriteAsync(erp, 20, 3, mix, "A1", a);
            await GeneratorRun.WriteAsync(erp, 20, 3, mix, "A1", b);
            await GeneratorRun.WriteAsync(erp, 20, 3, mix, "A2", c);
            Assert.Equal(File.ReadAllText(Path.Combine(a, "manifest.json")), File.ReadAllText(Path.Combine(b, "manifest.json")));
            foreach (var f in Directory.GetFiles(a, "*.pdf"))
                Assert.Equal(File.ReadAllBytes(f), File.ReadAllBytes(Path.Combine(b, Path.GetFileName(f))));

            var first = JsonSerializer.Deserialize<List<ManifestEntry>>(File.ReadAllText(Path.Combine(a, "manifest.json")), GeneratorRun.ManifestJson)!;
            var third = JsonSerializer.Deserialize<List<ManifestEntry>>(File.ReadAllText(Path.Combine(c, "manifest.json")), GeneratorRun.ManifestJson)!;
            var shared = first.Select(x => x.InvoiceNumber).Intersect(third.Select(x => x.InvoiceNumber)).ToList();
            Assert.All(shared, n => Assert.Contains(erp.Invoices, i => i.Number == n)); // only intentional duplicates repeat
        }
        finally { foreach (var d in new[] { a, b, c }) Directory.Delete(d, true); }
    }
}
