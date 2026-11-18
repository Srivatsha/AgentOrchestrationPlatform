// File: InvoiceFactory.cs. Builds the planned set of fake invoices (documents plus expected outcomes) from an ERP
// snapshot. Fully deterministic for a given snapshot, seed, mix and batch token.
using System.Text.RegularExpressions;

namespace AgentPlatform.DemoLab.InvoiceGenerator;

/// <summary>A planned invoice together with what an AP check should conclude.</summary>
public sealed record GeneratedInvoice(InvoiceDoc Doc, string TemplateName, string CaseType, string ExpectedOutcome, string[] ExpectedReasons)
{
    /// <summary>File name of the PDF: VENDORCODE_INVOICENUMBER.pdf.</summary>
    public string FileName => $"{Doc.VendorCode}_{Doc.InvoiceNumber}.pdf";
}

/// <summary>Plans invoices by case type.</summary>
public static class InvoiceFactory
{
    /// <summary>The case types in manifest order.</summary>
    public static readonly string[] CaseTypes = { "clean", "price_mismatch", "quantity_mismatch", "missing_po", "duplicate", "unknown_vendor" };

    /// <summary>Default mix, weights summing to 100.</summary>
    public const string DefaultMix = "clean=50,price_mismatch=12,quantity_mismatch=10,missing_po=10,duplicate=10,unknown_vendor=8";

    /// <summary>The three layouts, assigned per vendor.</summary>
    public static readonly IInvoiceTemplate[] Templates = { new ClassicTemplate(), new ModernTemplate(), new TwoColumnTemplate() };

    private static readonly string[] UnknownNames =
    {
        "Orbitus Trading Ltd", "Zenith Parts Co", "Lumina Wholesale LLC", "Quarryfield Supplies", "Tamarind Logistics GmbH",
        "Vantage Point Services", "Halcyon Imports Inc", "Marlowe and Finch Ltd",
    };

    /// <summary>Parses "name=weight,..." into a validated dictionary of case weights.</summary>
    public static Dictionary<string, int> ParseMix(string mix)
    {
        var result = new Dictionary<string, int>();
        foreach (var part in mix.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var kv = part.Split('=');
            if (kv.Length != 2 || !CaseTypes.Contains(kv[0]) || !int.TryParse(kv[1], out var w) || w < 0)
                throw new ArgumentException($"Invalid mix entry '{part}'. Case types: {string.Join(", ", CaseTypes)}.");
            result[kv[0]] = w;
        }
        if (result.Values.Sum() == 0) throw new ArgumentException("Mix weights must not all be zero.");
        return result;
    }

    /// <summary>
    /// Turns weights into per-case counts that sum to count (largest remainder), then lists them shuffled.
    /// Steps: floor each share, hand the leftover to the largest fractional parts (ties by case order), shuffle with the seed.
    /// </summary>
    public static List<string> Plan(int count, Dictionary<string, int> mix, Random rnd)
    {
        var total = (double)mix.Values.Sum();
        var shares = CaseTypes.Where(mix.ContainsKey).Select(c => (Case: c, Exact: count * mix[c] / total)).ToList();
        var counts = shares.ToDictionary(s => s.Case, s => (int)Math.Floor(s.Exact));
        var left = count - counts.Values.Sum();
        foreach (var s in shares.OrderByDescending(s => s.Exact - Math.Floor(s.Exact)).Take(left)) counts[s.Case]++;
        var list = counts.SelectMany(kv => Enumerable.Repeat(kv.Key, kv.Value)).ToList();
        for (var i = list.Count - 1; i > 0; i--) { var j = rnd.Next(i + 1); (list[i], list[j]) = (list[j], list[i]); }
        return list;
    }

    /// <summary>
    /// Creates the invoices.
    /// Steps: plan the case list; for each entry pick source data (a PO from a shuffled pool without replacement, an
    /// existing invoice for duplicates, a synthetic vendor for unknown_vendor), build lines, totals, dates and number,
    /// and record the expected outcome and reasons. Invoice numbers are PREFIX-BATCH-SEQ, except duplicates, which reuse
    /// the existing ERP number on purpose.
    /// </summary>
    public static List<GeneratedInvoice> Create(ErpSnapshot erp, int count, int seed, Dictionary<string, int> mix, string batch)
    {
        var rnd = new Random(seed);
        var plan = Plan(count, mix, rnd);
        var vendors = erp.Vendors.ToDictionary(v => v.Code);
        var invoicedPos = erp.Invoices.Where(i => i.PoNumber is not null).Select(i => i.PoNumber!).ToHashSet();
        var activePos = erp.PurchaseOrders.Where(p => !vendors[p.VendorCode].Blocked && p.Lines.Count > 0).ToList();
        var fullyBillable = activePos.Where(p => p.Status != "Open" && !invoicedPos.Contains(p.PoNumber)).ToList();
        var partials = fullyBillable.Where(p => p.Status == "PartiallyReceived").ToList();
        var duplicates = new Queue<SnapInvoice>(Shuffle(erp.Invoices.ToList(), rnd));
        var existingPoNumbers = erp.PurchaseOrders.Select(p => p.PoNumber).ToHashSet();
        var cleanPool = new Queue<SnapPo>(Shuffle(fullyBillable.ToList(), rnd));
        var qtyPool = new Queue<SnapPo>(Shuffle(partials.ToList(), rnd));

        SnapPo Next(Queue<SnapPo> q, List<SnapPo> source)
        {
            if (q.Count == 0) foreach (var p in Shuffle(source.ToList(), rnd)) q.Enqueue(p);
            return q.Dequeue();
        }

        var result = new List<GeneratedInvoice>();
        for (var seq = 1; seq <= plan.Count; seq++)
        {
            var kind = plan[seq - 1];
            switch (kind)
            {
                case "clean":
                {
                    var po = Next(cleanPool, fullyBillable); var v = vendors[po.VendorCode];
                    var lines = po.Lines.Where(l => l.Received > 0).Select(l => Line(l.ItemCode, l.Description, l.Received, l.UnitPrice, l.Uom, l.TaxRate)).ToList();
                    result.Add(Build(kind, v, po.PoNumber, po.Currency, lines, Date(po, rnd), seq, batch, rnd, "auto_approve"));
                    break;
                }
                case "price_mismatch":
                {
                    var po = Next(cleanPool, fullyBillable); var v = vendors[po.VendorCode];
                    var received = po.Lines.Where(l => l.Received > 0).ToList();
                    var target = rnd.Next(received.Count);
                    var lines = received.Select((l, i) => Line(l.ItemCode, l.Description, l.Received,
                        i == target ? Money(l.UnitPrice * (1.10m + rnd.Next(0, 21) / 100m)) : l.UnitPrice, l.Uom, l.TaxRate)).ToList();
                    result.Add(Build(kind, v, po.PoNumber, po.Currency, lines, Date(po, rnd), seq, batch, rnd, "exception", "PRICE_MISMATCH"));
                    break;
                }
                case "quantity_mismatch":
                {
                    var po = Next(qtyPool, partials); var v = vendors[po.VendorCode];
                    var short_ = po.Lines.Where(l => l.Received < l.Ordered).ToList();
                    var target = short_[rnd.Next(short_.Count)];
                    var lines = po.Lines.Where(l => l.Received > 0 || l == target).Select(l => l == target
                        ? Line(l.ItemCode, l.Description, l.Received + Math.Max(1, Math.Round(l.Received * 0.3m)), l.UnitPrice, l.Uom, l.TaxRate)
                        : Line(l.ItemCode, l.Description, l.Received, l.UnitPrice, l.Uom, l.TaxRate)).ToList();
                    result.Add(Build(kind, v, po.PoNumber, po.Currency, lines, Date(po, rnd), seq, batch, rnd, "exception", "QTY_EXCEEDS_RECEIPT"));
                    break;
                }
                case "missing_po":
                {
                    var src = activePos[rnd.Next(activePos.Count)]; var v = vendors[src.VendorCode];
                    var lines = src.Lines.Take(1 + rnd.Next(Math.Min(3, src.Lines.Count)))
                        .Select(l => Line(l.ItemCode, l.Description, Math.Max(1, Math.Round(l.Ordered / 2)), l.UnitPrice, l.Uom, l.TaxRate)).ToList();
                    string? poNumber = null;
                    if (rnd.Next(2) == 0) { do { poNumber = $"PO-{rnd.Next(900000, 999999)}"; } while (existingPoNumbers.Contains(poNumber)); }
                    result.Add(Build(kind, v, poNumber, src.Currency, lines, new DateTime(2026, 10, 1).AddDays(rnd.Next(0, 40)), seq, batch, rnd, "exception", "PO_NOT_FOUND"));
                    break;
                }
                case "duplicate":
                {
                    if (duplicates.Count == 0) throw new InvalidOperationException("Not enough existing ERP invoices for the requested number of duplicate cases.");
                    var existing = duplicates.Dequeue(); var v = vendors[existing.VendorCode];
                    var po = erp.PurchaseOrders.First(p => p.PoNumber == existing.PoNumber);
                    var lines = po.Lines.Where(l => l.Received > 0).Select(l => Line(l.ItemCode, l.Description, l.Received, l.UnitPrice, l.Uom, l.TaxRate)).ToList();
                    result.Add(Build(kind, v, po.PoNumber, po.Currency, lines, existing.Date, seq, batch, rnd, "exception", "DUPLICATE_INVOICE", existing.Number));
                    break;
                }
                default: // unknown_vendor
                {
                    var src = activePos[rnd.Next(activePos.Count)];
                    var name = UnknownNames[rnd.Next(UnknownNames.Length)];
                    var code = $"X{9001 + rnd.Next(0, 900)}";
                    var v = new SnapVendor(code, name, $"{rnd.Next(1, 300)} Pop-up Street", $"{rnd.Next(10000, 99999)} Springfield", "US", $"{rnd.Next(10, 99)}-{rnd.Next(1000000, 9999999)}",
                        "USD", "Net 30", false, "Anonymous Savings Bank", null, rnd.NextInt64(1000000000, 9999999999).ToString(), rnd.Next(100000000, 999999999).ToString());
                    var lines = src.Lines.Take(1 + rnd.Next(Math.Min(3, src.Lines.Count)))
                        .Select(l => Line(l.ItemCode, l.Description, Math.Max(1, Math.Round(l.Ordered / 2)), l.UnitPrice, l.Uom, l.TaxRate)).ToList();
                    result.Add(Build(kind, v, null, "USD", lines, new DateTime(2026, 10, 1).AddDays(rnd.Next(0, 40)), seq, batch, rnd, "exception", "VENDOR_NOT_FOUND"));
                    break;
                }
            }
        }
        return result;
    }

    /// <summary>Rounds a price to two decimals.</summary>
    private static decimal Money(decimal v) => AgentPlatform.DemoLab.ErpDb.Money.R(v);

    /// <summary>Builds a line, computing the net line total.</summary>
    private static InvoiceLineDoc Line(string item, string desc, decimal qty, decimal price, string uom, decimal tax) =>
        new(item, desc, qty, price, AgentPlatform.DemoLab.ErpDb.Money.Net(qty, price), uom, tax);

    /// <summary>Invoice date: after the last receipt (or the PO date) by one to ten days.</summary>
    private static DateTime Date(SnapPo po, Random rnd) => (po.LastReceipt ?? po.PoDate).AddDays(rnd.Next(1, 11));

    /// <summary>Fisher-Yates shuffle using the supplied generator.</summary>
    private static List<T> Shuffle<T>(List<T> list, Random rnd)
    {
        for (var i = list.Count - 1; i > 0; i--) { var j = rnd.Next(i + 1); (list[i], list[j]) = (list[j], list[i]); }
        return list;
    }

    /// <summary>
    /// Assembles the document: totals (tax per line on the net amount), due date from the payment terms, the vendor's
    /// template, and the invoice number (own number for duplicates, otherwise PREFIX-BATCH-SEQ).
    /// </summary>
    private static GeneratedInvoice Build(string kind, SnapVendor v, string? poNumber, string currency, List<InvoiceLineDoc> lines, DateTime date,
        int seq, string batch, Random rnd, string outcome, string? reason = null, string? ownNumber = null)
    {
        var template = Templates[Math.Abs(v.Code.Aggregate(7, (h, c) => h * 31 + c)) % Templates.Length];
        var prefix = template.Name switch { "classic" => "INV", "modern" => "BIL", _ => "RMT" };
        var number = ownNumber ?? $"{prefix}-{batch}-{seq:0000}";
        var subtotal = lines.Sum(l => l.LineTotal);
        var tax = lines.Sum(l => AgentPlatform.DemoLab.ErpDb.Money.Tax(l.LineTotal, l.TaxRate));
        var days = int.TryParse(Regex.Match(v.PaymentTerms, @"Net (\d+)").Groups[1].Value, out var d) ? d : 30;
        var doc = new InvoiceDoc(v.Code, v.Name, v.Address1, v.CityLine, v.Country, v.TaxId, number, date, date.AddDays(days), poNumber, currency,
            lines, subtotal, tax, subtotal + tax, v.PaymentTerms, v.BankName, v.Iban, v.AccountNumber, v.RoutingNumber);
        return new GeneratedInvoice(doc, template.Name, kind, outcome, reason is null ? Array.Empty<string>() : new[] { reason });
    }
}
