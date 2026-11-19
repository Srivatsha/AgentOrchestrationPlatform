// File: ErpRepository.cs. Read-only, parameterised SQL access for the mock ERP API, and the response record types.
// Every query uses SqlParameter values; no SQL text is built from request input. Development only.
using Microsoft.Data.SqlClient;

namespace AgentPlatform.DemoLab.ErpApi;

/// <summary>Bank details of a vendor (fake data).</summary>
public sealed record BankDetails(string BankName, string? Iban, string? AccountNumber, string? RoutingNumber);
/// <summary>Postal address of a vendor.</summary>
public sealed record Address(string Line1, string City, string PostalCode, string Country);
/// <summary>A vendor master record.</summary>
public sealed record Vendor(string Code, string Name, string TaxId, Address Address, string Currency, string PaymentTerms,
    string Status, string Industry, BankDetails Bank);
/// <summary>A purchase order line with the quantity received so far.</summary>
public sealed record PurchaseOrderLine(int LineNo, string ItemCode, string Description, decimal QtyOrdered, decimal QtyReceived,
    decimal UnitPrice, string Uom, decimal TaxRate);
/// <summary>A purchase order header with the number of lines and its net value.</summary>
public sealed record PurchaseOrderSummary(string PoNumber, string VendorCode, string VendorName, DateOnly PoDate, string Currency,
    string Status, string Buyer, int LineCount, decimal NetTotal);
/// <summary>A purchase order with its lines.</summary>
public sealed record PurchaseOrder(string PoNumber, string VendorCode, string VendorName, DateOnly PoDate, string Currency,
    string Status, string Buyer, IReadOnlyList<PurchaseOrderLine> Lines);
/// <summary>A goods receipt line.</summary>
public sealed record ReceiptLine(int PoLineNo, string ItemCode, decimal QtyReceived);
/// <summary>A goods receipt.</summary>
public sealed record Receipt(string ReceiptNo, string PoNumber, DateOnly ReceiptDate, IReadOnlyList<ReceiptLine> Lines);
/// <summary>An existing posted invoice.</summary>
public sealed record InvoiceLookup(string VendorCode, string InvoiceNumber, string? PoNumber, DateOnly InvoiceDate, decimal Amount,
    string Currency, string Status);
/// <summary>An approved payment record written by the AP workflow's governed tool into the ap.ApprovedPayments sink.</summary>
public sealed record Payment(string InvoiceNumber, string VendorCode, string? PoNumber, decimal Amount, string Currency, string Decision,
    string DecidedBy, DateTimeOffset DecidedAt, string RunId, string IdempotencyKey, DateTimeOffset RecordedAt);
/// <summary>One page of results.</summary>
public sealed record Page<T>(IReadOnlyList<T> Items, int PageNumber, int PageSize, int Total);

/// <summary>Reads ERP data using the read-only connection.</summary>
public sealed class ErpRepository
{
    private readonly string _connectionString;

    /// <summary>Creates a repository over the given connection string.</summary>
    public ErpRepository(string connectionString) => _connectionString = connectionString;

    private const string VendorSelect = @"SELECT Code, Name, TaxId, AddressLine1, City, PostalCode, Country, Currency, PaymentTerms,
        Status, Industry, BankName, Iban, AccountNumber, RoutingNumber FROM erp.Vendors";

    /// <summary>Maps the current vendor row.</summary>
    private static Vendor MapVendor(SqlDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2),
        new Address(r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6)), r.GetString(7), r.GetString(8),
        r.GetString(9), r.GetString(10), new BankDetails(r.GetString(11), N(r, 12), N(r, 13), N(r, 14)));

    /// <summary>Returns a nullable string column.</summary>
    private static string? N(SqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    /// <summary>Escapes LIKE wildcards so user text is matched literally.</summary>
    private static string LikePattern(string q) => "%" + q.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%";

    /// <summary>Runs a query and maps every row.</summary>
    private async Task<List<T>> QueryAsync<T>(string sql, Func<SqlDataReader, T> map, params SqlParameter[] parameters)
    {
        await using var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 15 };
        cmd.Parameters.AddRange(parameters);
        await using var reader = await cmd.ExecuteReaderAsync();
        var list = new List<T>();
        while (await reader.ReadAsync()) list.Add(map(reader));
        return list;
    }

    /// <summary>Runs a scalar COUNT query.</summary>
    private async Task<int> CountAsync(string sql, params SqlParameter[] parameters)
    {
        await using var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 15 };
        cmd.Parameters.AddRange(parameters);
        return (int)(await cmd.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// Lists vendors.
    /// Steps: build a LIKE pattern from q (wildcards escaped), count matches, fetch the requested page ordered by code.
    /// </summary>
    public async Task<Page<Vendor>> ListVendorsAsync(string? q, int page, int pageSize)
    {
        var pattern = string.IsNullOrWhiteSpace(q) ? null : LikePattern(q.Trim());
        const string where = " WHERE (@p IS NULL OR Code LIKE @p OR Name LIKE @p)";
        SqlParameter P() => new("@p", pattern is null ? DBNull.Value : pattern);
        var total = await CountAsync("SELECT COUNT(*) FROM erp.Vendors" + where, P());
        var items = await QueryAsync(VendorSelect + where + " ORDER BY Code OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY", MapVendor,
            P(), new SqlParameter("@skip", (page - 1) * pageSize), new SqlParameter("@take", pageSize));
        return new Page<Vendor>(items, page, pageSize, total);
    }

    /// <summary>Gets one vendor by code, or null.</summary>
    public async Task<Vendor?> GetVendorAsync(string code) =>
        (await QueryAsync(VendorSelect + " WHERE Code = @c", MapVendor, new SqlParameter("@c", code))).FirstOrDefault();

    /// <summary>
    /// Lists purchase orders filtered by vendor code and status.
    /// Steps: filter with optional parameters, count, then page ordered by PO number with line count and net value.
    /// </summary>
    public async Task<Page<PurchaseOrderSummary>> ListPurchaseOrdersAsync(string? vendor, string? status, int page, int pageSize)
    {
        const string from = @" FROM erp.PurchaseOrders po JOIN erp.Vendors v ON v.VendorId = po.VendorId
            WHERE (@v IS NULL OR v.Code = @v) AND (@s IS NULL OR po.Status = @s)";
        SqlParameter V() => new("@v", string.IsNullOrWhiteSpace(vendor) ? DBNull.Value : vendor);
        SqlParameter S() => new("@s", string.IsNullOrWhiteSpace(status) ? DBNull.Value : status);
        var total = await CountAsync("SELECT COUNT(*)" + from, V(), S());
        var items = await QueryAsync(@"SELECT po.PoNumber, v.Code, v.Name, po.PoDate, po.Currency, po.Status, po.Buyer,
              (SELECT COUNT(*) FROM erp.PurchaseOrderLines l WHERE l.PoId = po.PoId),
              (SELECT COALESCE(SUM(ROUND(l.QtyOrdered * l.UnitPrice, 2)), 0) FROM erp.PurchaseOrderLines l WHERE l.PoId = po.PoId)" + from +
            " ORDER BY po.PoNumber OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY",
            r => new PurchaseOrderSummary(r.GetString(0), r.GetString(1), r.GetString(2), DateOnly.FromDateTime(r.GetDateTime(3)),
                r.GetString(4), r.GetString(5), r.GetString(6), r.GetInt32(7), r.GetDecimal(8)),
            V(), S(), new SqlParameter("@skip", (page - 1) * pageSize), new SqlParameter("@take", pageSize));
        return new Page<PurchaseOrderSummary>(items, page, pageSize, total);
    }

    /// <summary>
    /// Gets a purchase order with its lines and received quantity per line, or null.
    /// Steps: load the header, then the lines with a correlated SUM over goods receipt lines.
    /// </summary>
    public async Task<PurchaseOrder?> GetPurchaseOrderAsync(string poNumber)
    {
        var header = (await QueryAsync(@"SELECT po.PoId, po.PoNumber, v.Code, v.Name, po.PoDate, po.Currency, po.Status, po.Buyer
            FROM erp.PurchaseOrders po JOIN erp.Vendors v ON v.VendorId = po.VendorId WHERE po.PoNumber = @n",
            r => (Id: r.GetInt32(0), Po: r.GetString(1), Code: r.GetString(2), Name: r.GetString(3), Date: DateOnly.FromDateTime(r.GetDateTime(4)),
                  Cur: r.GetString(5), St: r.GetString(6), Buyer: r.GetString(7)), new SqlParameter("@n", poNumber))).FirstOrDefault();
        if (header.Po is null) return null;
        var lines = await QueryAsync(@"SELECT l.[LineNo], l.ItemCode, l.Description, l.QtyOrdered,
              COALESCE((SELECT SUM(g.QtyReceived) FROM erp.GoodsReceiptLines g WHERE g.PoLineId = l.PoLineId), 0),
              l.UnitPrice, l.Uom, l.TaxRate FROM erp.PurchaseOrderLines l WHERE l.PoId = @id ORDER BY l.[LineNo]",
            r => new PurchaseOrderLine(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetDecimal(4), r.GetDecimal(5),
                r.GetString(6), r.GetDecimal(7)), new SqlParameter("@id", header.Id));
        return new PurchaseOrder(header.Po, header.Code, header.Name, header.Date, header.Cur, header.St, header.Buyer, lines);
    }

    /// <summary>
    /// Lists goods receipts, optionally for one PO or one receipt number.
    /// Steps: select receipt lines joined to PO lines, group them into receipts in memory preserving order.
    /// </summary>
    public async Task<List<Receipt>> GetReceiptsAsync(string? poNumber, string? receiptNo)
    {
        var rows = await QueryAsync(@"SELECT gr.ReceiptNo, po.PoNumber, gr.ReceiptDate, l.[LineNo], l.ItemCode, g.QtyReceived
            FROM erp.GoodsReceipts gr JOIN erp.PurchaseOrders po ON po.PoId = gr.PoId
            JOIN erp.GoodsReceiptLines g ON g.ReceiptId = gr.ReceiptId JOIN erp.PurchaseOrderLines l ON l.PoLineId = g.PoLineId
            WHERE (@po IS NULL OR po.PoNumber = @po) AND (@rn IS NULL OR gr.ReceiptNo = @rn)
            ORDER BY gr.ReceiptNo, l.[LineNo]",
            r => (No: r.GetString(0), Po: r.GetString(1), Date: DateOnly.FromDateTime(r.GetDateTime(2)),
                  Line: new ReceiptLine(r.GetInt32(3), r.GetString(4), r.GetDecimal(5))),
            new SqlParameter("@po", (object?)poNumber ?? DBNull.Value), new SqlParameter("@rn", (object?)receiptNo ?? DBNull.Value));
        return rows.GroupBy(x => x.No).Select(g => new Receipt(g.Key, g.First().Po, g.First().Date, g.Select(x => x.Line).ToList())).ToList();
    }

    /// <summary>Looks up an existing invoice by vendor code and invoice number, or null.</summary>
    public async Task<InvoiceLookup?> LookupInvoiceAsync(string vendorCode, string number) =>
        (await QueryAsync(@"SELECT v.Code, i.InvoiceNumber, po.PoNumber, i.InvoiceDate, i.Amount, i.Currency, i.Status
            FROM erp.Invoices i JOIN erp.Vendors v ON v.VendorId = i.VendorId LEFT JOIN erp.PurchaseOrders po ON po.PoId = i.PoId
            WHERE v.Code = @v AND i.InvoiceNumber = @n",
            r => new InvoiceLookup(r.GetString(0), r.GetString(1), N(r, 2), DateOnly.FromDateTime(r.GetDateTime(3)), r.GetDecimal(4),
                r.GetString(5), r.GetString(6)),
            new SqlParameter("@v", vendorCode), new SqlParameter("@n", number))).FirstOrDefault();

    private const string PaymentSelect = @"SELECT InvoiceNumber, VendorCode, PoNumber, Amount, Currency, Decision, DecidedBy, DecidedAtUtc,
        RunId, IdempotencyKey, RecordedAtUtc FROM ap.ApprovedPayments";

    /// <summary>Maps the current payment row (the stored UTC times become UTC offsets).</summary>
    private static Payment MapPayment(SqlDataReader r) => new(r.GetString(0), r.GetString(1), N(r, 2), r.GetDecimal(3), r.GetString(4), r.GetString(5),
        r.GetString(6), new DateTimeOffset(DateTime.SpecifyKind(r.GetDateTime(7), DateTimeKind.Utc)), r.GetString(8), r.GetString(9),
        new DateTimeOffset(DateTime.SpecifyKind(r.GetDateTime(10), DateTimeKind.Utc)));

    /// <summary>
    /// Lists approved payments (read only; the API never writes them, a separate restricted login does).
    /// Steps: optional vendor filter parameter, count, then a page ordered by payment id.
    /// </summary>
    public async Task<Page<Payment>> ListPaymentsAsync(string? vendor, int page, int pageSize)
    {
        const string where = " WHERE (@v IS NULL OR VendorCode = @v)";
        SqlParameter V() => new("@v", string.IsNullOrWhiteSpace(vendor) ? DBNull.Value : vendor);
        var total = await CountAsync("SELECT COUNT(*) FROM ap.ApprovedPayments" + where, V());
        var items = await QueryAsync(PaymentSelect + where + " ORDER BY PaymentId OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY", MapPayment,
            V(), new SqlParameter("@skip", (page - 1) * pageSize), new SqlParameter("@take", pageSize));
        return new Page<Payment>(items, page, pageSize, total);
    }

    /// <summary>Gets one approved payment by its idempotency key, or null.</summary>
    public async Task<Payment?> GetPaymentAsync(string idempotencyKey) =>
        (await QueryAsync(PaymentSelect + " WHERE IdempotencyKey = @k", MapPayment, new SqlParameter("@k", idempotencyKey))).FirstOrDefault();

    /// <summary>Opens and closes a connection to prove the database is reachable (used by health).</summary>
    public async Task<bool> PingAsync()
    {
        try { await CountAsync("SELECT 1"); return true; } catch (SqlException) { return false; }
    }
}
