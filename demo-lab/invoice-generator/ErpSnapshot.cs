// File: ErpSnapshot.cs. Reads the ERP data the generator needs straight from SQL Server (read-only queries, ordered for
// determinism). Connection string comes from the caller (env DEMOLAB_ERP_CONNECTION, the read-only login).
using Microsoft.Data.SqlClient;

namespace AgentPlatform.DemoLab.InvoiceGenerator;

/// <summary>A vendor as the generator sees it.</summary>
public sealed record SnapVendor(string Code, string Name, string Address1, string CityLine, string Country, string TaxId, string Currency,
    string PaymentTerms, bool Blocked, string BankName, string? Iban, string? AccountNumber, string? RoutingNumber);
/// <summary>A purchase order line with its received quantity.</summary>
public sealed record SnapLine(int LineNo, string ItemCode, string Description, decimal Ordered, decimal Received, decimal UnitPrice, string Uom, decimal TaxRate);
/// <summary>A purchase order with lines and last receipt date.</summary>
public sealed record SnapPo(string PoNumber, string VendorCode, string Currency, string Status, DateTime PoDate, DateTime? LastReceipt, IReadOnlyList<SnapLine> Lines);
/// <summary>An existing posted invoice.</summary>
public sealed record SnapInvoice(string VendorCode, string Number, string? PoNumber, DateTime Date, decimal Amount, string Currency);

/// <summary>The ERP data set loaded into memory.</summary>
public sealed record ErpSnapshot(IReadOnlyList<SnapVendor> Vendors, IReadOnlyList<SnapPo> PurchaseOrders, IReadOnlyList<SnapInvoice> Invoices)
{
    /// <summary>
    /// Loads vendors, purchase orders (with lines, received quantities and last receipt date) and existing invoices.
    /// Steps: four ordered queries on one connection, then group lines by PO in memory.
    /// </summary>
    public static async Task<ErpSnapshot> LoadAsync(string connectionString)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();

        var vendors = new List<SnapVendor>();
        await using (var r = await new SqlCommand(@"SELECT Code, Name, AddressLine1, PostalCode + N' ' + City, Country, TaxId, Currency, PaymentTerms,
            Status, BankName, Iban, AccountNumber, RoutingNumber FROM erp.Vendors ORDER BY Code", conn).ExecuteReaderAsync())
            while (await r.ReadAsync())
                vendors.Add(new SnapVendor(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
                    r.GetString(7), r.GetString(8) == "Blocked", r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10),
                    r.IsDBNull(11) ? null : r.GetString(11), r.IsDBNull(12) ? null : r.GetString(12)));

        var lines = new Dictionary<string, List<SnapLine>>();
        await using (var r = await new SqlCommand(@"SELECT po.PoNumber, l.[LineNo], l.ItemCode, l.Description, l.QtyOrdered,
            COALESCE((SELECT SUM(g.QtyReceived) FROM erp.GoodsReceiptLines g WHERE g.PoLineId = l.PoLineId), 0), l.UnitPrice, l.Uom, l.TaxRate
            FROM erp.PurchaseOrderLines l JOIN erp.PurchaseOrders po ON po.PoId = l.PoId ORDER BY po.PoNumber, l.[LineNo]", conn).ExecuteReaderAsync())
            while (await r.ReadAsync())
            {
                if (!lines.TryGetValue(r.GetString(0), out var list)) lines[r.GetString(0)] = list = new();
                list.Add(new SnapLine(r.GetInt32(1), r.GetString(2), r.GetString(3), r.GetDecimal(4), r.GetDecimal(5), r.GetDecimal(6), r.GetString(7), r.GetDecimal(8)));
            }

        var pos = new List<SnapPo>();
        await using (var r = await new SqlCommand(@"SELECT po.PoNumber, v.Code, po.Currency, po.Status, po.PoDate,
            (SELECT MAX(g.ReceiptDate) FROM erp.GoodsReceipts g WHERE g.PoId = po.PoId)
            FROM erp.PurchaseOrders po JOIN erp.Vendors v ON v.VendorId = po.VendorId ORDER BY po.PoNumber", conn).ExecuteReaderAsync())
            while (await r.ReadAsync())
                pos.Add(new SnapPo(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetDateTime(4), r.IsDBNull(5) ? null : r.GetDateTime(5),
                    lines.TryGetValue(r.GetString(0), out var l) ? l : new List<SnapLine>()));

        var invoices = new List<SnapInvoice>();
        await using (var r = await new SqlCommand(@"SELECT v.Code, i.InvoiceNumber, po.PoNumber, i.InvoiceDate, i.Amount, i.Currency
            FROM erp.Invoices i JOIN erp.Vendors v ON v.VendorId = i.VendorId LEFT JOIN erp.PurchaseOrders po ON po.PoId = i.PoId
            ORDER BY v.Code, i.InvoiceNumber", conn).ExecuteReaderAsync())
            while (await r.ReadAsync())
                invoices.Add(new SnapInvoice(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetDateTime(3), r.GetDecimal(4), r.GetString(5)));
        return new ErpSnapshot(vendors, pos, invoices);
    }
}
