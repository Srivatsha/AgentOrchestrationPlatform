// File: ErpDataGenerator.cs. Deterministic generator of the demo lab ERP data set (vendors, purchase orders, lines,
// goods receipts, existing invoices). A fixed Random seed and a fixed base date give identical data on every run.
// All names, tax ids, addresses and bank details are fake. Development only.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgentPlatform.DemoLab.ErpDb;

/// <summary>A vendor row.</summary>
public sealed record VendorRow(int VendorId, string Code, string Name, string TaxId, string AddressLine1, string City,
    string PostalCode, string Country, string Currency, string PaymentTerms, string Status, string Industry,
    string BankName, string? Iban, string? AccountNumber, string? RoutingNumber, decimal DefaultTaxRate);

/// <summary>A purchase order header row.</summary>
public sealed record PoRow(int PoId, string PoNumber, int VendorId, DateTime PoDate, string Currency, string Status, string Buyer);

/// <summary>A purchase order line row.</summary>
public sealed record PoLineRow(int PoLineId, int PoId, int LineNo, string ItemCode, string Description, decimal QtyOrdered,
    decimal UnitPrice, string Uom, decimal TaxRate);

/// <summary>A goods receipt header row.</summary>
public sealed record ReceiptRow(int ReceiptId, string ReceiptNo, int PoId, DateTime ReceiptDate);

/// <summary>A goods receipt line row.</summary>
public sealed record ReceiptLineRow(int ReceiptLineId, int ReceiptId, int PoLineId, decimal QtyReceived);

/// <summary>An existing posted invoice row (used for duplicate detection).</summary>
public sealed record InvoiceRow(int InvoiceId, int VendorId, string InvoiceNumber, int? PoId, DateTime InvoiceDate,
    decimal Amount, string Currency, string Status);

/// <summary>Money arithmetic shared by the seed and the invoice generator so totals agree to the cent.</summary>
public static class Money
{
    /// <summary>Rounds a monetary value to two decimals, half away from zero.</summary>
    public static decimal R(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    /// <summary>Net amount of a line: quantity times unit price, rounded.</summary>
    public static decimal Net(decimal qty, decimal price) => R(qty * price);

    /// <summary>Tax of a net amount at the given percentage rate, rounded.</summary>
    public static decimal Tax(decimal net, decimal ratePct) => R(net * ratePct / 100m);
}

/// <summary>The complete generated data set.</summary>
public sealed class ErpDataSet
{
    /// <summary>Vendors.</summary>
    public List<VendorRow> Vendors { get; } = new();
    /// <summary>Purchase orders.</summary>
    public List<PoRow> PurchaseOrders { get; } = new();
    /// <summary>Purchase order lines.</summary>
    public List<PoLineRow> PoLines { get; } = new();
    /// <summary>Goods receipts.</summary>
    public List<ReceiptRow> Receipts { get; } = new();
    /// <summary>Goods receipt lines.</summary>
    public List<ReceiptLineRow> ReceiptLines { get; } = new();
    /// <summary>Existing posted invoices.</summary>
    public List<InvoiceRow> Invoices { get; } = new();

    /// <summary>
    /// SHA-256 over the JSON of every table, a fingerprint for determinism checks.
    /// Steps: serialise each list (culture invariant) in a fixed order, hash the concatenation, return hex.
    /// </summary>
    public string Checksum()
    {
        var sb = new StringBuilder();
        sb.Append(JsonSerializer.Serialize(Vendors)).Append(JsonSerializer.Serialize(PurchaseOrders))
          .Append(JsonSerializer.Serialize(PoLines)).Append(JsonSerializer.Serialize(Receipts))
          .Append(JsonSerializer.Serialize(ReceiptLines)).Append(JsonSerializer.Serialize(Invoices));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}

/// <summary>Generates the ERP data set.</summary>
public static class ErpDataGenerator
{
    /// <summary>The default seed; the lab always uses it unless told otherwise.</summary>
    public const int DefaultSeed = 20261118;

    private sealed record Item(string Code, string Desc, string Uom, decimal Usd, int MinQty, int MaxQty, int Cat);
    private sealed record Country(string Cc, string Currency, decimal Fx, decimal[] Taxes, string[] Cities, bool UsesIban, string Legal);

    private static readonly string[] Industries = { "Office Supplies", "IT Hardware", "Freight and Logistics", "Facility Maintenance", "Packaging", "Safety Equipment", "Cleaning and Hygiene" };

    private static readonly string[][] NamePools =
    {
        new[] { "Brightline Office Supplies", "Paperworks", "Clearview Stationers", "Deskmate Furniture", "Pinnacle Office Direct", "Harbor Paper Merchants" },
        new[] { "Nimbus Computing", "Vertex Hardware", "Gridline Networks", "Pixelforge Systems", "Kestrel IT Distribution", "Bluepeak Technologies" },
        new[] { "Meridian Freight", "Swiftlane Logistics", "Anchor Point Shipping", "Redwood Cargo", "Tradewind Forwarders", "Cobalt Express" },
        new[] { "Ironclad Facility Services", "Evergreen Maintenance", "Summit Building Care", "Keystone Technical Services", "Northgate Repairs", "Fixwell Engineering" },
        new[] { "Boxcraft Packaging", "Wrapsmith", "Packwise Industries", "Crateworks", "Sealtight Supplies", "Palletline" },
        new[] { "Guardian Safety Gear", "Ridgeback PPE", "Shieldwell", "Bastion Workwear", "Safeguard Industrial", "Firstline Protection" },
        new[] { "Sparklean Supplies", "Purewave Hygiene", "Brightsweep Services", "Cleancore", "Tidyworks", "Freshstart Janitorial" },
    };

    private static readonly Item[] Catalogue =
    {
        new("OFF-1001", "A4 Copy Paper 80gsm", "Box", 38.50m, 5, 60, 0), new("OFF-1002", "Ballpoint Pens Blue (50)", "Box", 12.90m, 10, 80, 0),
        new("OFF-1003", "Stapler Heavy Duty", "Each", 18.75m, 2, 20, 0), new("OFF-1004", "Ring Binder A4", "Each", 3.20m, 20, 200, 0),
        new("OFF-1005", "Whiteboard Markers (12)", "Box", 14.40m, 5, 40, 0), new("OFF-1006", "Ergonomic Desk Chair", "Each", 189m, 1, 15, 0),
        new("OFF-1007", "Sit-Stand Desk", "Each", 449m, 1, 10, 0),
        new("IT-2001", "Laptop 14in i7 16GB", "Each", 1349m, 2, 25, 1), new("IT-2002", "27in LED Monitor", "Each", 279m, 2, 30, 1),
        new("IT-2003", "USB-C Docking Station", "Each", 159m, 2, 30, 1), new("IT-2004", "Wireless Keyboard and Mouse", "Each", 49m, 5, 60, 1),
        new("IT-2005", "24-Port Gigabit Switch", "Each", 389m, 1, 8, 1), new("IT-2006", "Cat6 Patch Cable 2m", "Each", 3.90m, 50, 400, 1),
        new("IT-2007", "1TB NVMe SSD", "Each", 94m, 3, 40, 1), new("IT-2008", "Network Firewall Appliance", "Each", 1850m, 1, 3, 1),
        new("FRT-3001", "Domestic Freight Pallet", "Pallet", 145m, 1, 12, 2), new("FRT-3002", "Express Parcel Delivery", "Each", 24.50m, 5, 80, 2),
        new("FRT-3003", "Ocean Freight 20ft Container", "Container", 2650m, 1, 3, 2), new("FRT-3004", "Customs Clearance Fee", "Each", 185m, 1, 4, 2),
        new("FRT-3005", "Warehouse Handling", "Hour", 42m, 4, 60, 2),
        new("MNT-4001", "HVAC Quarterly Service", "Visit", 520m, 1, 4, 3), new("MNT-4002", "Elevator Inspection", "Visit", 380m, 1, 2, 3),
        new("MNT-4003", "Fire Extinguisher Refill", "Each", 32m, 5, 40, 3), new("MNT-4004", "Electrical Repair Labour", "Hour", 85m, 2, 40, 3),
        new("MNT-4005", "Replacement LED Panel", "Each", 46m, 4, 60, 3), new("MNT-4006", "Plumbing Call-Out", "Visit", 160m, 1, 5, 3),
        new("PKG-5001", "Corrugated Box 400x300x300", "Each", 1.85m, 200, 3000, 4), new("PKG-5002", "Bubble Wrap Roll 50m", "Roll", 21m, 5, 60, 4),
        new("PKG-5003", "Packing Tape 48mm (36)", "Case", 39m, 2, 30, 4), new("PKG-5004", "Stretch Film 500mm", "Roll", 14.50m, 10, 100, 4),
        new("PKG-5005", "Pallet Corner Guards", "Pack", 28m, 5, 40, 4), new("PKG-5006", "Euro Pallet", "Each", 17m, 20, 200, 4),
        new("SAF-6001", "Safety Helmet", "Each", 14.90m, 10, 100, 5), new("SAF-6002", "High-Vis Vest", "Each", 6.50m, 20, 200, 5),
        new("SAF-6003", "Nitrile Gloves (100)", "Box", 11.50m, 10, 100, 5), new("SAF-6004", "Safety Boots", "Pair", 64m, 5, 40, 5),
        new("SAF-6005", "First Aid Kit 50 Person", "Each", 58m, 2, 15, 5),
        new("CLN-7001", "Floor Cleaner 5L", "Can", 17.40m, 5, 40, 6), new("CLN-7002", "Microfibre Cloths (20)", "Pack", 13m, 5, 60, 6),
        new("CLN-7003", "Hand Soap Refill 5L", "Can", 22m, 5, 40, 6), new("CLN-7004", "Waste Bags 120L (100)", "Roll", 19.80m, 5, 50, 6),
        new("CLN-7005", "Janitorial Service Monthly", "Month", 1250m, 1, 3, 6),
    };

    private static readonly Country[] Countries =
    {
        new("US", "USD", 1m, new[] { 0m, 6m, 8.25m }, new[] { "Chicago", "Austin", "Denver" }, false, "LLC"),
        new("GB", "GBP", 0.79m, new[] { 20m }, new[] { "Manchester", "Leeds" }, true, "Ltd"),
        new("DE", "EUR", 0.92m, new[] { 19m }, new[] { "Hamburg", "Munich" }, true, "GmbH"),
        new("FR", "EUR", 0.92m, new[] { 20m }, new[] { "Lyon", "Lille" }, true, "SAS"),
        new("NL", "EUR", 0.92m, new[] { 21m }, new[] { "Rotterdam", "Utrecht" }, true, "BV"),
        new("IN", "INR", 83m, new[] { 18m }, new[] { "Pune", "Chennai" }, false, "Pvt Ltd"),
        new("SG", "SGD", 1.35m, new[] { 9m }, new[] { "Singapore" }, false, "Pte Ltd"),
        new("CA", "CAD", 1.36m, new[] { 5m, 13m }, new[] { "Toronto", "Calgary" }, false, "Inc"),
        new("AU", "AUD", 1.52m, new[] { 10m }, new[] { "Melbourne", "Perth" }, false, "Pty Ltd"),
    };

    private static readonly string[] Banks = { "First Meridian Bank", "Harbourtrust Bank", "Unity Savings Bank", "Crestline Bank", "Lakeshore Commerce Bank" };
    private static readonly string[] Streets = { "Industrial Way", "Commerce Street", "Harbour Road", "Mill Lane", "Enterprise Avenue", "Station Road" };
    private static readonly string[] Terms = { "Net 15", "Net 30", "Net 30", "Net 45", "Net 60", "2/10 Net 30" };
    private static readonly string[] Buyers = { "Alice Morgan", "Brian Okafor", "Carla Jimenez", "Dev Patel", "Elena Rossi", "Frank Weber" };
    private static readonly HashSet<int> BlockedVendorIndexes = new() { 12, 30 };

    /// <summary>
    /// Generates the whole data set from a seed.
    /// Steps: build 40 vendors; assign 150 purchase orders a shuffled receipt state (45 closed, 52 partial, 53 open);
    /// create lines from the vendor's industry catalogue; create 1 or 2 receipts per received PO; post 25 invoices
    /// against received POs with amounts equal to the received value.
    /// </summary>
    public static ErpDataSet Generate(int seed = DefaultSeed)
    {
        var rnd = new Random(seed);
        var set = new ErpDataSet();
        var baseDate = new DateTime(2026, 6, 1);

        for (var i = 0; i < 40; i++) set.Vendors.Add(MakeVendor(rnd, i));

        var states = new List<string>();
        states.AddRange(Enumerable.Repeat("Closed", 45));
        states.AddRange(Enumerable.Repeat("PartiallyReceived", 52));
        states.AddRange(Enumerable.Repeat("Open", 53));
        for (var i = states.Count - 1; i > 0; i--) { var j = rnd.Next(i + 1); (states[i], states[j]) = (states[j], states[i]); }

        var lineId = 0; var receiptId = 0; var receiptLineId = 0;
        var priceFactor = set.Vendors.Select(_ => 0.92m + rnd.Next(0, 21) / 100m).ToArray();
        for (var p = 0; p < 150; p++)
        {
            var vendor = set.Vendors[rnd.Next(set.Vendors.Count)];
            var poDate = baseDate.AddDays(rnd.Next(0, 95));
            var po = new PoRow(p + 1, $"PO-{100001 + p}", vendor.VendorId, poDate, vendor.Currency, states[p], Buyers[rnd.Next(Buyers.Length)]);
            set.PurchaseOrders.Add(po);

            var pool = Catalogue.Where(c => c.Cat == (vendor.VendorId - 1) % 7).ToList();
            var wanted = Math.Min(pool.Count, 1 + (int)Math.Floor(Math.Pow(rnd.NextDouble(), 1.5) * 8));
            var country = Countries.First(c => c.Cc == vendor.Country);
            var lines = new List<PoLineRow>();
            for (var l = 0; l < wanted; l++)
            {
                var item = pool[rnd.Next(pool.Count)]; pool.Remove(item);
                var qty = rnd.Next(item.MinQty, item.MaxQty + 1);
                if (states[p] == "PartiallyReceived" && l == 0 && qty < 4) qty = 4 * Math.Max(1, item.MaxQty / 4);
                var price = Money.R(item.Usd * country.Fx * priceFactor[vendor.VendorId - 1]);
                lines.Add(new PoLineRow(++lineId, po.PoId, l + 1, item.Code, item.Desc, qty, price, item.Uom, vendor.DefaultTaxRate));
            }
            set.PoLines.AddRange(lines);
            if (states[p] == "Open") continue;

            // Received quantity per line, then split over one or two receipts.
            var received = new decimal[lines.Count];
            for (var l = 0; l < lines.Count; l++)
            {
                if (states[p] == "Closed") received[l] = lines[l].QtyOrdered;
                else
                {
                    var frac = l == 0 ? 2 : rnd.Next(0, 4);
                    received[l] = Math.Floor(lines[l].QtyOrdered * frac / 4m);
                }
            }
            var split = rnd.Next(1, 3);
            var first = received.Select(r => split == 1 ? r : Math.Ceiling(r / 2m)).ToArray();
            var second = received.Select((r, k) => r - first[k]).ToArray();
            var d = poDate.AddDays(rnd.Next(4, 15));
            foreach (var part in split == 1 ? new[] { first } : new[] { first, second })
            {
                if (part.All(q => q == 0)) continue;
                var rc = new ReceiptRow(++receiptId, $"GR-{200000 + receiptId}", po.PoId, d);
                set.Receipts.Add(rc);
                for (var l = 0; l < lines.Count; l++)
                    if (part[l] > 0) set.ReceiptLines.Add(new ReceiptLineRow(++receiptLineId, rc.ReceiptId, lines[l].PoLineId, part[l]));
                d = d.AddDays(rnd.Next(5, 16));
            }
        }

        // Existing posted invoices against received purchase orders.
        var receivedPos = set.PurchaseOrders.Where(p => p.Status != "Open").ToList();
        for (var i = receivedPos.Count - 1; i > 0; i--) { var j = rnd.Next(i + 1); (receivedPos[i], receivedPos[j]) = (receivedPos[j], receivedPos[i]); }
        var usedNumbers = new HashSet<string>();
        for (var i = 0; i < 25; i++)
        {
            var po = receivedPos[i];
            var vendor = set.Vendors.First(v => v.VendorId == po.VendorId);
            decimal amount = 0;
            foreach (var line in set.PoLines.Where(l => l.PoId == po.PoId))
            {
                var qty = set.ReceiptLines.Where(r => r.PoLineId == line.PoLineId).Sum(r => r.QtyReceived);
                var net = Money.Net(qty, line.UnitPrice);
                amount += net + Money.Tax(net, line.TaxRate);
            }
            string number;
            do { number = $"SI-{rnd.Next(10000, 99999)}"; } while (!usedNumbers.Add(vendor.Code + number));
            var last = set.Receipts.Where(r => r.PoId == po.PoId).Max(r => r.ReceiptDate);
            var status = i % 5 == 0 ? "OnHold" : i % 3 == 0 ? "Paid" : "Posted";
            set.Invoices.Add(new InvoiceRow(i + 1, vendor.VendorId, number, po.PoId, last.AddDays(rnd.Next(2, 13)), amount, po.Currency, status));
        }
        return set;
    }

    /// <summary>PO number prefix of the partial-delivery lab purchase orders (PO-300001 to PO-300008).</summary>
    public const string PartialPoPrefix = "PO-3000";
    /// <summary>PO number prefix of the foreign-currency lab purchase orders (PO-300101 to PO-300104).</summary>
    public const string ForeignPoPrefix = "PO-3001";
    /// <summary>PO number prefix of the long multi-page lab purchase orders (PO-300201 to PO-300204).</summary>
    public const string MultiPagePoPrefix = "PO-3002";
    /// <summary>PO number the seeder uses to decide whether the lab extras are already loaded.</summary>
    public const string ExtrasMarkerPo = "PO-300001";

    /// <summary>True for purchase orders that belong to the lab extras (the base data set only uses PO-1xxxxx numbers).</summary>
    public static bool IsExtraPo(string poNumber) => poNumber.StartsWith("PO-3", StringComparison.Ordinal);

    /// <summary>
    /// Generates the additional lab data (phase 2): purchase orders the new invoice case types need. Rows only ever ADD to the base
    /// data set (new ids and numbers above every base value), so a database seeded before this existed can be topped up and the
    /// base rows never change.
    /// Steps: derive the vendors from Generate(seed) (same seed gives the same vendors as the base seed); use a second Random
    /// (seed xor a constant) so the base stream is untouched; build 8 partially received POs with three lines and three goods
    /// receipts each (about 70 percent of every line delivered in total); 4 closed POs in USD whose vendor's own currency is not
    /// USD; and 4 closed POs of 18 lines (distinct items) that make a two-page invoice.
    /// </summary>
    public static ErpDataSet GenerateLabExtras(int seed = DefaultSeed)
    {
        var vendors = Generate(seed).Vendors.Where(v => v.Status == "Active").ToList();
        var rnd = new Random(seed ^ 0x5EED1AB);
        var set = new ErpDataSet();
        var baseDate = new DateTime(2026, 8, 1);
        int poId = 1000, lineId = 10000, receiptId = 1000, receiptLineId = 10000;

        PoRow AddPo(string number, VendorRow v, string currency, string status)
        {
            var po = new PoRow(++poId, number, v.VendorId, baseDate.AddDays(rnd.Next(0, 60)), currency, status, Buyers[rnd.Next(Buyers.Length)]);
            set.PurchaseOrders.Add(po);
            return po;
        }
        PoLineRow AddLine(PoRow po, int lineNo, Item item, int qty, decimal price, decimal tax)
        {
            var l = new PoLineRow(++lineId, po.PoId, lineNo, item.Code, item.Desc, qty, price, item.Uom, tax);
            set.PoLines.Add(l);
            return l;
        }
        ReceiptRow AddReceipt(PoRow po, DateTime date)
        {
            var r = new ReceiptRow(++receiptId, $"GR-{300000 + receiptId}", po.PoId, date);
            set.Receipts.Add(r);
            return r;
        }
        decimal FxOf(VendorRow v) => Countries.First(c => c.Cc == v.Country).Fx;

        // 1. Partial deliveries: three receipts per PO, each line delivered in 25 / 25 / 20 percent slices of the ordered quantity.
        for (var i = 0; i < 8; i++)
        {
            var v = vendors[rnd.Next(vendors.Count)];
            var po = AddPo($"{PartialPoPrefix}{i + 1:00}", v, v.Currency, "PartiallyReceived");
            var pool = Catalogue.Where(c => c.Cat == (v.VendorId - 1) % 7 && c.MaxQty >= 10).ToList();
            var lines = new List<PoLineRow>();
            for (var l = 0; l < 3; l++)
            {
                var item = pool[rnd.Next(pool.Count)]; pool.Remove(item);
                var qty = rnd.Next(Math.Max(item.MinQty, 12), Math.Max(item.MaxQty, 12) + 1);
                lines.Add(AddLine(po, l + 1, item, qty, Money.R(item.Usd * FxOf(v)), v.DefaultTaxRate));
            }
            var date = po.PoDate.AddDays(rnd.Next(4, 12));
            foreach (var slice in new[] { 0.25m, 0.25m, 0.20m })
            {
                var rc = AddReceipt(po, date);
                foreach (var line in lines)
                    set.ReceiptLines.Add(new ReceiptLineRow(++receiptLineId, rc.ReceiptId, line.PoLineId, Math.Floor(line.QtyOrdered * slice)));
                date = date.AddDays(rnd.Next(5, 12));
            }
        }

        // 2. Foreign currency: the PO is in USD, the vendor invoices in its own (non-USD) currency.
        var foreign = vendors.Where(v => v.Currency != "USD").OrderBy(_ => rnd.Next()).ToList();
        for (var i = 0; i < 4; i++)
        {
            var v = foreign[i];
            var po = AddPo($"{ForeignPoPrefix}{i + 1:00}", v, "USD", "Closed");
            var pool = Catalogue.Where(c => c.Cat == (v.VendorId - 1) % 7).ToList();
            var rc = AddReceipt(po, po.PoDate.AddDays(rnd.Next(5, 15)));
            for (var l = 0; l < 2; l++)
            {
                var item = pool[rnd.Next(pool.Count)]; pool.Remove(item);
                var qty = rnd.Next(item.MinQty, item.MaxQty + 1);
                var line = AddLine(po, l + 1, item, qty, Money.R(item.Usd), v.DefaultTaxRate);
                set.ReceiptLines.Add(new ReceiptLineRow(++receiptLineId, rc.ReceiptId, line.PoLineId, qty));
            }
        }

        // 3. Long purchase orders: 18 lines with distinct items, one full receipt; the invoice runs onto a second page.
        for (var i = 0; i < 4; i++)
        {
            var v = vendors[rnd.Next(vendors.Count)];
            var po = AddPo($"{MultiPagePoPrefix}{i + 1:00}", v, v.Currency, "Closed");
            var rc = AddReceipt(po, po.PoDate.AddDays(rnd.Next(5, 15)));
            var start = rnd.Next(Catalogue.Length);
            for (var l = 0; l < 18; l++)
            {
                var item = Catalogue[(start + l) % Catalogue.Length];
                var qty = rnd.Next(item.MinQty, Math.Min(item.MaxQty, item.MinQty + 10) + 1);
                var line = AddLine(po, l + 1, item, qty, Money.R(item.Usd * FxOf(v)), v.DefaultTaxRate);
                set.ReceiptLines.Add(new ReceiptLineRow(++receiptLineId, rc.ReceiptId, line.PoLineId, qty));
            }
        }
        return set;
    }

    /// <summary>
    /// Builds one fake vendor.
    /// Steps: industry by index mod 7, name from that industry's pool plus the country's legal suffix, fake tax id and
    /// bank details (IBAN with invalid check digits 00, or account plus routing), payment terms, blocked flag.
    /// </summary>
    private static VendorRow MakeVendor(Random rnd, int i)
    {
        var country = Countries[rnd.Next(Countries.Length)];
        var cat = i % 7;
        var name = $"{NamePools[cat][(i / 7) % 6]} {country.Legal}";
        var taxId = country.Cc == "US" ? $"{rnd.Next(10, 99)}-{rnd.Next(1000000, 9999999)}" : $"{country.Cc}{rnd.Next(100000000, 999999999)}";
        string? iban = null, account = null, routing = null;
        if (country.UsesIban) iban = $"{country.Cc}00 {rnd.Next(1000, 9999)} {rnd.Next(1000, 9999)} {rnd.Next(1000, 9999)} {rnd.Next(1000, 9999)} {rnd.Next(10, 99)}";
        else { account = rnd.NextInt64(1000000000, 9999999999).ToString(); routing = rnd.Next(100000000, 999999999).ToString(); }
        return new VendorRow(i + 1, $"V{1001 + i}", name, taxId, $"{rnd.Next(1, 400)} {Streets[rnd.Next(Streets.Length)]}",
            country.Cities[rnd.Next(country.Cities.Length)], $"{rnd.Next(10000, 99999)}", country.Cc, country.Currency,
            Terms[rnd.Next(Terms.Length)], BlockedVendorIndexes.Contains(i) ? "Blocked" : "Active", Industries[cat],
            Banks[rnd.Next(Banks.Length)], iban, account, routing, country.Taxes[rnd.Next(country.Taxes.Length)]);
    }
}
