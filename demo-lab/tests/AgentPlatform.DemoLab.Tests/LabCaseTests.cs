// File: LabCaseTests.cs. Tests of the phase 2 invoice case types (partial delivery, tax error, rounding, credit note, foreign currency,
// multi-page, scanned): each case has the ERP relationship and expected outcome it claims, its PDF text extracts correctly (both pages of
// the multi-page layout, every template), and the scanned PDF has no text layer at all.
using System.Globalization;
using System.Text.Json;
using AgentPlatform.DemoLab.ErpDb;
using AgentPlatform.DemoLab.InvoiceGenerator;
using Microsoft.Data.SqlClient;
using Xunit;
using PdfDocument = UglyToad.PdfPig.PdfDocument;

namespace AgentPlatform.DemoLab.Tests;

/// <summary>Case type tests for the phase 2 additions.</summary>
[Collection("sql")]
public class LabCaseTests
{
    private readonly SqlFixture _sql;

    /// <summary>Receives the shared fixture.</summary>
    public LabCaseTests(SqlFixture sql) => _sql = sql;

    /// <summary>Formats money the way the invoices print it.</summary>
    private static string M(decimal v) => v.ToString("N2", CultureInfo.InvariantCulture);

    /// <summary>
    /// Generates a batch with the given mix into a temp folder, runs the checks, and removes the folder.
    /// Steps: load the ERP snapshot, write count invoices with the mix, call the check with the snapshot, entries and folder.
    /// </summary>
    private async Task WithBatch(string mix, int count, Func<ErpSnapshot, List<ManifestEntry>, string, Task> check)
    {
        Skip.IfNot(_sql.Available, _sql.SkipReason);
        var erp = await ErpSnapshot.LoadAsync(_sql.ConnectionString);
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "demolab-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var entries = await GeneratorRun.WriteAsync(erp, count, 21, InvoiceFactory.ParseMix(mix), "L2", dir);
            Assert.Equal(count, entries.Count);
            await check(erp, entries, dir);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Counts the goods receipts of a purchase order straight from the database.</summary>
    private async Task<int> ReceiptCount(string poNumber)
    {
        await using var conn = new SqlConnection(_sql.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand("SELECT COUNT(*) FROM erp.GoodsReceipts g JOIN erp.PurchaseOrders p ON p.PoId = g.PoId WHERE p.PoNumber = @p", conn);
        cmd.Parameters.AddWithValue("@p", poNumber);
        return (int)(await cmd.ExecuteScalarAsync())!;
    }

    /// <summary>Partial delivery: PO received over three receipts; one variant bills the received quantities (pass), the other bills more (exception).</summary>
    [SkippableFact]
    public async Task PartialDelivery_BilledReceivedPasses_OverReceivedFails() => await WithBatch("partial_delivery=1", 12, async (erp, m, dir) =>
    {
        var pos = erp.PurchaseOrders.ToDictionary(p => p.PoNumber);
        Assert.Equal(6, m.Count(x => x.Variant == "billed_received"));
        Assert.Equal(6, m.Count(x => x.Variant == "over_received"));
        foreach (var e in m)
        {
            Assert.Equal("partial_delivery", e.CaseType);
            var po = pos[e.PoNumber!];
            Assert.StartsWith(ErpDataGenerator.PartialPoPrefix, po.PoNumber);
            Assert.Equal(3, await ReceiptCount(po.PoNumber));
            Assert.Equal(po.Lines.Count, e.Lines.Count);
            Assert.All(po.Lines, l => Assert.True(l.Received > 0 && l.Received < l.Ordered)); // partially received on every line
            var billed = e.Lines.Select(l => (Billed: l, Po: po.Lines.First(x => x.ItemCode == l.ItemCode))).ToList();
            if (e.Variant == "billed_received")
            {
                Assert.All(billed, b => Assert.Equal(b.Po.Received, b.Billed.Qty));
                Assert.Equal("auto_approve", e.ExpectedOutcome);
                Assert.Empty(e.ExpectedReasons);
            }
            else
            {
                Assert.Single(billed, b => b.Billed.Qty > b.Po.Received);
                Assert.All(billed, b => Assert.True(b.Billed.Qty <= b.Po.Ordered));
                Assert.Equal("exception", e.ExpectedOutcome);
                Assert.Equal(new[] { "QTY_EXCEEDS_RECEIVED" }, e.ExpectedReasons);
            }
            var text = GeneratorTests.TextOf(Path.Combine(dir, e.File));
            Assert.Contains(e.InvoiceNumber, text);
            Assert.Contains(M(e.Total), text);
        }
        await Task.CompletedTask;
    });

    /// <summary>Tax error: the tax amount differs from the line rates by far more than the rounding tolerance, and the document still adds up.</summary>
    [SkippableFact]
    public async Task TaxError_TaxIsOffBeyondTolerance() => await WithBatch("tax_error=1", 8, async (erp, m, dir) =>
    {
        foreach (var e in m)
        {
            var correct = e.Lines.Sum(l => Money.Tax(l.LineTotal, erp.PurchaseOrders.First(p => p.PoNumber == e.PoNumber).Lines.First(x => x.ItemCode == l.ItemCode).TaxRate));
            Assert.True(Math.Abs(e.Tax - correct) >= 1.00m, $"{e.File}: tax {e.Tax} vs {correct}");
            Assert.True(Math.Abs(e.Tax - correct) > InvoiceFactory.RoundingTolerance);
            Assert.Equal(e.Subtotal + e.Tax, e.Total);
            Assert.Equal("exception", e.ExpectedOutcome);
            Assert.Equal(new[] { "TAX_MISMATCH" }, e.ExpectedReasons);
            Assert.Contains(e.Variant, new[] { "tax_over", "tax_under" });
            Assert.Contains(M(e.Tax), GeneratorTests.TextOf(Path.Combine(dir, e.File)));
        }
        Assert.Contains(m, e => e.Variant == "tax_over");
        Assert.Contains(m, e => e.Variant == "tax_under");
        await Task.CompletedTask;
    });

    /// <summary>Rounding: exactly one line total is one cent off quantity x price, the document total stays within tolerance, expected pass.</summary>
    [SkippableFact]
    public async Task Rounding_OneCentOff_WithinToleranceAndPasses() => await WithBatch("rounding=1", 8, async (erp, m, dir) =>
    {
        foreach (var e in m)
        {
            var po = erp.PurchaseOrders.First(p => p.PoNumber == e.PoNumber);
            var off = e.Lines.Where(l => l.LineTotal != Money.Net(l.Qty, l.UnitPrice)).ToList();
            Assert.Single(off);
            Assert.Equal(0.01m, Math.Abs(off[0].LineTotal - Money.Net(off[0].Qty, off[0].UnitPrice)));
            var exactTotal = e.Lines.Sum(l => Money.Net(l.Qty, l.UnitPrice) + Money.Tax(Money.Net(l.Qty, l.UnitPrice), po.Lines.First(x => x.ItemCode == l.ItemCode).TaxRate));
            Assert.True(Math.Abs(e.Total - exactTotal) <= InvoiceFactory.RoundingTolerance, $"{e.File}: {e.Total} vs {exactTotal}");
            Assert.Equal("auto_approve", e.ExpectedOutcome);
            Assert.Empty(e.ExpectedReasons);
            Assert.Contains(M(e.Total), GeneratorTests.TextOf(Path.Combine(dir, e.File)));
        }
        await Task.CompletedTask;
    });

    /// <summary>Credit note: a negative document that names an earlier ERP invoice of the same vendor; expected route is an exception with CREDIT_NOTE.</summary>
    [SkippableFact]
    public async Task CreditNote_IsNegative_AndReferencesAnEarlierInvoice() => await WithBatch("credit_note=1", 6, async (erp, m, dir) =>
    {
        foreach (var e in m)
        {
            Assert.True(e.Total < 0 && e.Subtotal < 0 && e.Tax <= 0);
            Assert.All(e.Lines, l => Assert.True(l.Qty < 0 && l.LineTotal < 0));
            Assert.StartsWith("CN-", e.InvoiceNumber);
            Assert.Contains(erp.Invoices, i => i.VendorCode == e.VendorCode && i.Number == e.CreditsInvoice);
            Assert.Equal("exception", e.ExpectedOutcome);
            Assert.Equal(new[] { "CREDIT_NOTE" }, e.ExpectedReasons);
            var text = GeneratorTests.TextOf(Path.Combine(dir, e.File));
            Assert.Contains("CREDIT NOTE", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(e.CreditsInvoice!, text);
            Assert.Contains(M(e.Total), text); // printed with its minus sign
            Assert.Contains(e.InvoiceNumber, text);
        }
        await Task.CompletedTask;
    });

    /// <summary>Foreign currency: the invoice currency differs from the PO currency; expected CURRENCY_MISMATCH.</summary>
    [SkippableFact]
    public async Task ForeignCurrency_DiffersFromPoCurrency() => await WithBatch("foreign_currency=1", 6, async (erp, m, dir) =>
    {
        foreach (var e in m)
        {
            var po = erp.PurchaseOrders.First(p => p.PoNumber == e.PoNumber);
            Assert.Equal("USD", po.Currency);
            Assert.NotEqual(po.Currency, e.Currency);
            Assert.Equal(erp.Vendors.First(v => v.Code == e.VendorCode).Currency, e.Currency);
            Assert.Equal("exception", e.ExpectedOutcome);
            Assert.Equal(new[] { "CURRENCY_MISMATCH" }, e.ExpectedReasons);
            var text = GeneratorTests.TextOf(Path.Combine(dir, e.File));
            Assert.Contains(e.Currency, text);
            Assert.Contains(M(e.Total), text);
        }
        await Task.CompletedTask;
    });

    /// <summary>Multi-page from the database: two pages, 18 lines, expected pass; both pages carry the expected text.</summary>
    [SkippableFact]
    public async Task MultiPage_GeneratedInvoice_HasTwoPagesWithAllLines() => await WithBatch("multi_page=1", 6, async (erp, m, dir) =>
    {
        foreach (var e in m)
        {
            Assert.Equal(2, e.PageCount);
            Assert.Equal(18, e.Lines.Count);
            Assert.Equal("auto_approve", e.ExpectedOutcome);
            Assert.StartsWith(ErpDataGenerator.MultiPagePoPrefix, e.PoNumber);
            using var pdf = PdfDocument.Open(Path.Combine(dir, e.File));
            Assert.Equal(2, pdf.NumberOfPages);
            string p1 = pdf.GetPage(1).Text, p2 = pdf.GetPage(2).Text;
            Assert.Contains(e.InvoiceNumber, p1);
            Assert.Contains(e.Lines[0].Description, p1);
            Assert.Contains(e.Lines[9].Description, p1);
            Assert.DoesNotContain(e.Lines[10].Description, p1);
            Assert.Contains("Continued on next page", p1);
            Assert.Contains(e.Lines[10].Description, p2);
            Assert.Contains(e.Lines[17].Description, p2);
            Assert.Contains(M(e.Total), p2);
            Assert.DoesNotContain(M(e.Total), p1);
            Assert.All(e.Lines, l => Assert.Contains(l.ItemCode, p1 + p2));
        }
        await Task.CompletedTask;
    });

    /// <summary>An 18-line invoice with distinct, easy-to-spot lines.</summary>
    private static InvoiceDoc LongDoc()
    {
        var lines = Enumerable.Range(1, 18).Select(i => new InvoiceLineDoc($"CODE-{i:00}", $"Item number {i} description", i, 10m + i, i * (10m + i), "Each", 19m)).ToList();
        var sub = lines.Sum(l => l.LineTotal);
        var tax = Math.Round(sub * 0.19m, 2);
        return new InvoiceDoc("V9999", "Sample Vendor GmbH", "12 Test Street", "10115 Berlin", "DE", "DE123456789", "INV-LONG-0001", new DateTime(2026, 10, 5),
            new DateTime(2026, 11, 4), "PO-300201", "EUR", lines, sub, tax, sub + tax, "Net 30", "Test Bank", "DE00 1234 5678 9012 3456 78", null, null);
    }

    /// <summary>Template, a header word that must repeat on page 2.</summary>
    public static IEnumerable<object[]> TemplateHeaders() => new[]
    {
        new object[] { 0, "Line Total" }, new object[] { 1, "AMOUNT" }, new object[] { 2, "Code" },
    };

    /// <summary>
    /// Every template splits an 18-line invoice over two pages: page 1 ends with the continued marker and no totals, page 2 repeats the
    /// table header, carries the continuation heading, the remaining rows in order, then the totals, with page numbers on both pages.
    /// </summary>
    [Theory]
    [MemberData(nameof(TemplateHeaders))]
    public void MultiPage_EachTemplate_ContinuesOnPageTwo(int template, string headerWord)
    {
        var d = LongDoc();
        var bytes = InvoiceFactory.Templates[template].Render(d);
        using var pdf = PdfDocument.Open(bytes);
        Assert.Equal(2, pdf.NumberOfPages);
        string p1 = pdf.GetPage(1).Text, p2 = pdf.GetPage(2).Text;

        Assert.Contains(d.VendorName, p1);
        Assert.Contains(d.InvoiceNumber, p1);
        Assert.Contains(headerWord, p1);
        Assert.Contains("Item number 10 description", p1);
        Assert.DoesNotContain("Item number 11 description", p1);
        Assert.Contains("Continued on next page", p1);
        Assert.Contains("Page 1 of 2", p1);
        Assert.DoesNotContain("Subtotal", p1);
        Assert.DoesNotContain(M(d.Total), p1);

        Assert.Contains("Line items (continued)", p2);
        Assert.Contains(headerWord, p2); // table header repeated
        Assert.Contains(d.InvoiceNumber, p2);
        Assert.Contains("Page 2 of 2", p2);
        Assert.DoesNotContain("Continued on next page", p2);
        var at = p2.IndexOf("Line items (continued)", StringComparison.Ordinal);
        foreach (var token in new[] { headerWord }.Concat(Enumerable.Range(11, 8).Select(i => $"Item number {i} description")).Concat(new[] { "Subtotal", M(d.Subtotal), "Tax", M(d.Tax), M(d.Total) }))
        {
            var i = p2.IndexOf(token, at, StringComparison.Ordinal);
            Assert.True(i >= 0, $"'{token}' missing or out of order on page 2");
            at = i + token.Length;
        }
        Assert.All(d.Lines, l => Assert.Contains(l.ItemCode, p1 + p2));

        // No overlapping words on either page.
        for (var pg = 1; pg <= 2; pg++)
        {
            var words = pdf.GetPage(pg).GetWords().ToList();
            for (var i = 0; i < words.Count; i++)
                for (var j = i + 1; j < words.Count; j++)
                {
                    var a = words[i].BoundingBox; var b = words[j].BoundingBox;
                    Assert.False(a.Left < b.Right - 0.3 && b.Left < a.Right - 0.3 && a.Bottom < b.Top - 0.3 && b.Bottom < a.Top - 0.3,
                        $"page {pg}: '{words[i].Text}' overlaps '{words[j].Text}'");
                }
        }
    }

    /// <summary>Short invoices stay one page without a page number (phase 1 layouts are unchanged).</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ShortInvoice_StaysOnePage(int template)
    {
        using var pdf = PdfDocument.Open(InvoiceFactory.Templates[template].Render(GeneratorTests.SampleDoc()));
        Assert.Equal(1, pdf.NumberOfPages);
        Assert.DoesNotContain("Page 1 of", pdf.GetPage(1).Text);
        Assert.DoesNotContain("Continued on next page", pdf.GetPage(1).Text);
    }

    /// <summary>A credit note renders on every layout with its title, reference and negative amounts readable.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void CreditNote_EachTemplate_ShowsTitleReferenceAndNegativeTotal(int template)
    {
        var d = GeneratorTests.SampleDoc("CN-T-0001") with
        {
            Title = "CREDIT NOTE", CreditsInvoice = "SI-12345",
            Lines = new[] { new InvoiceLineDoc("IT-2001", "Laptop 14in i7 16GB", -2, 1240.50m, -2481.00m, "Each", 19m) },
            Subtotal = -2481.00m, Tax = -471.39m, Total = -2952.39m,
        };
        var text = GeneratorTests.TextOf(InvoiceFactory.Templates[template].Render(d));
        Assert.Contains("CREDIT NOTE", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SI-12345", text);
        Assert.Contains("-2,952.39", text);
        Assert.Contains("-2,481.00", text);
    }

    /// <summary>Scanned: the PDF is one image with no text layer (no letters, no text operators), the manifest expects NEEDS_OCR.</summary>
    [SkippableFact]
    public async Task Scanned_HasNoTextLayer_AndExpectsNeedsOcr() => await WithBatch("scanned=1", 3, async (erp, m, dir) =>
    {
        foreach (var e in m)
        {
            Assert.Equal("scanned", e.Template);
            Assert.False(e.HasTextLayer);
            Assert.Equal("exception", e.ExpectedOutcome);
            Assert.Equal(new[] { "NEEDS_OCR" }, e.ExpectedReasons);
            var path = Path.Combine(dir, e.File);
            var raw = System.Text.Encoding.Latin1.GetString(await File.ReadAllBytesAsync(path));
            Assert.Contains("/Subtype /Image", raw);
            Assert.DoesNotContain(" Tj", raw);   // no show-text operator anywhere in the file
            Assert.DoesNotContain("BT\n", raw);  // no text object
            using var pdf = PdfDocument.Open(path);
            Assert.Equal(1, pdf.NumberOfPages);
            var page = pdf.GetPage(1);
            Assert.Empty(page.Letters);
            Assert.Empty(page.GetWords());
            Assert.Equal("", page.Text.Trim());
            Assert.Single(page.GetImages());
        }
        await Task.CompletedTask;
    });

    /// <summary>The scanned page really contains the invoice drawn as pixels (not a blank page): the bitmap has ink in the title band and in the table.</summary>
    [Fact]
    public void ScannedRender_ContainsRasterisedInk()
    {
        var bytes = InvoiceFactory.Scanned.Render(GeneratorTests.SampleDoc());
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(bytes, 0, 5));
        using var pdf = PdfDocument.Open(bytes);
        var image = Assert.Single(pdf.GetPage(1).GetImages());
        Assert.Equal(1190, image.WidthInSamples);
        Assert.Equal(1684, image.HeightInSamples);
        Assert.True(image.TryGetPng(out var png) && png.Length > 1000);
        Assert.Throws<ArgumentException>(() => InvoiceFactory.Scanned.Render(GeneratorTests.SampleDoc() with
        {
            Lines = Enumerable.Range(0, 25).Select(i => new InvoiceLineDoc("X", "X", 1, 1, 1, "Each", 0)).ToList(),
        }));
    }

    /// <summary>The scanned render is deterministic (same bytes twice).</summary>
    [Fact]
    public void ScannedRender_IsDeterministic() =>
        Assert.Equal(InvoiceFactory.Scanned.Render(GeneratorTests.SampleDoc()), InvoiceFactory.Scanned.Render(GeneratorTests.SampleDoc()));

    /// <summary>The new default mix sums to 100 and names all 13 case types.</summary>
    [Fact]
    public void DefaultMix_CoversAllThirteenCaseTypes()
    {
        var mix = InvoiceFactory.ParseMix(InvoiceFactory.DefaultMix);
        Assert.Equal(13, InvoiceFactory.CaseTypes.Length);
        Assert.Equal(InvoiceFactory.CaseTypes.OrderBy(x => x), mix.Keys.OrderBy(x => x));
        Assert.Equal(100, mix.Values.Sum());
        Assert.Equal(100, InvoiceFactory.Plan(100, mix, new Random(1)).Count);
    }

    /// <summary>The default mix over 100 invoices: right counts, every non-scanned PDF extracts its key fields, expected outcomes per type, manifest file round-trips.</summary>
    [SkippableFact]
    public async Task DefaultMix_Of100_HasEveryCaseWithExpectedOutcome() => await WithBatch(InvoiceFactory.DefaultMix, 100, async (erp, m, dir) =>
    {
        var counts = m.GroupBy(x => x.CaseType).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(InvoiceFactory.ParseMix(InvoiceFactory.DefaultMix), counts);
        var expected = new Dictionary<string, (string Outcome, string? Reason)>
        {
            ["clean"] = ("auto_approve", null), ["price_mismatch"] = ("exception", "PRICE_MISMATCH"), ["quantity_mismatch"] = ("exception", "QTY_EXCEEDS_RECEIVED"),
            ["missing_po"] = ("exception", "PO_NOT_FOUND"), ["duplicate"] = ("exception", "DUPLICATE_INVOICE"), ["unknown_vendor"] = ("exception", "VENDOR_NOT_FOUND"),
            ["tax_error"] = ("exception", "TAX_MISMATCH"), ["rounding"] = ("auto_approve", null), ["credit_note"] = ("exception", "CREDIT_NOTE"),
            ["foreign_currency"] = ("exception", "CURRENCY_MISMATCH"), ["multi_page"] = ("auto_approve", null), ["scanned"] = ("exception", "NEEDS_OCR"),
        };
        foreach (var e in m)
        {
            if (e.CaseType == "partial_delivery") { Assert.Contains(e.Variant, new[] { "billed_received", "over_received" }); continue; }
            var (outcome, reason) = expected[e.CaseType];
            Assert.Equal(outcome, e.ExpectedOutcome);
            Assert.Equal(reason is null ? Array.Empty<string>() : new[] { reason }, e.ExpectedReasons);
        }
        foreach (var e in m.Where(x => x.HasTextLayer))
        {
            var text = GeneratorTests.TextOf(Path.Combine(dir, e.File));
            Assert.Contains(e.InvoiceNumber, text);
            Assert.Contains(e.VendorName, text);
            Assert.Contains(M(e.Total), text);
        }
        Assert.Equal(2, m.Count(x => !x.HasTextLayer));
        Assert.Equal(m.Count, m.Select(x => x.File).Distinct().Count());
        var fromFile = JsonSerializer.Deserialize<List<ManifestEntry>>(File.ReadAllText(Path.Combine(dir, "manifest.json")), GeneratorRun.ManifestJson)!;
        Assert.Equal(m.Select(x => (x.File, x.Variant, x.HasTextLayer, x.CreditsInvoice, x.PageCount)), fromFile.Select(x => (x.File, x.Variant, x.HasTextLayer, x.CreditsInvoice, x.PageCount)));
        await Task.CompletedTask;
    });

    /// <summary>With the phase 1 mix the generator draws only from the base purchase orders (lab extras never leak into phase 1 case types).</summary>
    [SkippableFact]
    public async Task LegacyMix_NeverUsesLabExtras() => await WithBatch(InvoiceFactory.LegacyMix, 60, async (erp, m, dir) =>
    {
        Assert.All(m, e => Assert.True(e.PoNumber is null || !ErpDataGenerator.IsExtraPo(e.PoNumber), e.File));
        Assert.All(m, e => Assert.DoesNotContain(e.CaseType, new[] { "partial_delivery", "tax_error", "rounding", "credit_note", "foreign_currency", "multi_page", "scanned" }));
        await Task.CompletedTask;
    });
}
