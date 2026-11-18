// File: ErpSeeder.cs. Applies the demo lab ERP schema and bulk-loads the deterministic data set into the lab database
// the supplied connection string names (only DemoLabErp or DemoLabErpTest_*; anything else is refused). Also creates the
// read-only login. Development only.
using System.Data;
using System.Reflection;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.DemoLab.ErpDb;

/// <summary>Schema, seed and read-only login operations against a SQL Server database.</summary>
public static class ErpSeeder
{
    /// <summary>
    /// Creates the schema (idempotent) and loads the data.
    /// Steps: refuse any database but the lab one (by name, then by DB_NAME()); optional reset (drop lab tables only); run 001_schema.sql; if the Vendors table is already populated skip
    /// loading, otherwise generate the data set from the seed and bulk-insert in foreign-key order inside one transaction.
    /// </summary>
    /// <returns>True when data was loaded, false when the database was already seeded.</returns>
    public static async Task<bool> SeedAsync(string connectionString, bool reset, int seed = ErpDataGenerator.DefaultSeed)
    {
        EnsureLabDatabaseName(new SqlConnectionStringBuilder(connectionString).InitialCatalog);
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        await EnsureConnectedToLabDatabaseAsync(conn);
        if (reset) await RunScriptAsync(conn, "sql.000_reset.sql");
        await RunScriptAsync(conn, "sql.001_schema.sql");

        await using (var count = new SqlCommand("SELECT COUNT(*) FROM erp.Vendors", conn))
            if ((int)(await count.ExecuteScalarAsync())! > 0) return false;

        var data = ErpDataGenerator.Generate(seed);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
        await Load(conn, tx, "erp.Vendors", data.Vendors,
            ("VendorId", typeof(int), v => v.VendorId), ("Code", typeof(string), v => v.Code), ("Name", typeof(string), v => v.Name),
            ("TaxId", typeof(string), v => v.TaxId), ("AddressLine1", typeof(string), v => v.AddressLine1), ("City", typeof(string), v => v.City),
            ("PostalCode", typeof(string), v => v.PostalCode), ("Country", typeof(string), v => v.Country), ("Currency", typeof(string), v => v.Currency),
            ("PaymentTerms", typeof(string), v => v.PaymentTerms), ("Status", typeof(string), v => v.Status), ("Industry", typeof(string), v => v.Industry),
            ("BankName", typeof(string), v => v.BankName), ("Iban", typeof(string), v => v.Iban), ("AccountNumber", typeof(string), v => v.AccountNumber),
            ("RoutingNumber", typeof(string), v => v.RoutingNumber));
        await Load(conn, tx, "erp.PurchaseOrders", data.PurchaseOrders,
            ("PoId", typeof(int), p => p.PoId), ("PoNumber", typeof(string), p => p.PoNumber), ("VendorId", typeof(int), p => p.VendorId),
            ("PoDate", typeof(DateTime), p => p.PoDate), ("Currency", typeof(string), p => p.Currency), ("Status", typeof(string), p => p.Status),
            ("Buyer", typeof(string), p => p.Buyer));
        await Load(conn, tx, "erp.PurchaseOrderLines", data.PoLines,
            ("PoLineId", typeof(int), l => l.PoLineId), ("PoId", typeof(int), l => l.PoId), ("LineNo", typeof(int), l => l.LineNo),
            ("ItemCode", typeof(string), l => l.ItemCode), ("Description", typeof(string), l => l.Description),
            ("QtyOrdered", typeof(decimal), l => l.QtyOrdered), ("UnitPrice", typeof(decimal), l => l.UnitPrice),
            ("Uom", typeof(string), l => l.Uom), ("TaxRate", typeof(decimal), l => l.TaxRate));
        await Load(conn, tx, "erp.GoodsReceipts", data.Receipts,
            ("ReceiptId", typeof(int), r => r.ReceiptId), ("ReceiptNo", typeof(string), r => r.ReceiptNo), ("PoId", typeof(int), r => r.PoId),
            ("ReceiptDate", typeof(DateTime), r => r.ReceiptDate));
        await Load(conn, tx, "erp.GoodsReceiptLines", data.ReceiptLines,
            ("ReceiptLineId", typeof(int), r => r.ReceiptLineId), ("ReceiptId", typeof(int), r => r.ReceiptId),
            ("PoLineId", typeof(int), r => r.PoLineId), ("QtyReceived", typeof(decimal), r => r.QtyReceived));
        await Load(conn, tx, "erp.Invoices", data.Invoices,
            ("InvoiceId", typeof(int), i => i.InvoiceId), ("VendorId", typeof(int), i => i.VendorId), ("InvoiceNumber", typeof(string), i => i.InvoiceNumber),
            ("PoId", typeof(int), i => i.PoId), ("InvoiceDate", typeof(DateTime), i => i.InvoiceDate), ("Amount", typeof(decimal), i => i.Amount),
            ("Currency", typeof(string), i => i.Currency), ("Status", typeof(string), i => i.Status));
        await tx.CommitAsync();
        return true;
    }

    /// <summary>
    /// Creates (or updates the password of) the read-only login and user in the lab database.
    /// Steps: reject passwords with quote characters or under 12 chars, refuse any database but the lab one, substitute
    /// the template token, run in batches.
    /// Requires an admin connection (server-level CREATE LOGIN).
    /// </summary>
    public static async Task CreateReadOnlyLoginAsync(string adminConnectionString, string password)
    {
        if (password.Length < 12 || password.IndexOfAny(new[] { '\'', '"', ';', '\\', '{', '}' }) >= 0)
            throw new ArgumentException("DEMOLAB_READER_PASSWORD must be at least 12 characters and contain none of ' \" ; \\ { }.");
        EnsureLabDatabaseName(new SqlConnectionStringBuilder(adminConnectionString).InitialCatalog);
        await using var conn = new SqlConnection(adminConnectionString);
        await conn.OpenAsync();
        await EnsureConnectedToLabDatabaseAsync(conn);
        await RunScriptAsync(conn, "sql.003_readonly_login.sql", ("{{READER_PASSWORD}}", password));
    }

    /// <summary>
    /// Throws unless the database name is the lab database (DemoLabErp) or a test database (DemoLabErpTest_ prefix).
    /// Steps: compare ordinally (case-insensitive); anything else, including an empty name (the login's default
    /// database, often master) and every AgentPlatform* database, is refused. Keeps the tool from seeding a schema
    /// into, or granting demolab_reader read access to, any other database even when run by hand.
    /// </summary>
    public static void EnsureLabDatabaseName(string? database)
    {
        var ok = !string.IsNullOrEmpty(database) &&
                 (database.Equals("DemoLabErp", StringComparison.OrdinalIgnoreCase) ||
                  database.StartsWith("DemoLabErpTest_", StringComparison.OrdinalIgnoreCase));
        if (!ok) throw new InvalidOperationException($"Refusing to use database '{database}': only DemoLabErp (or DemoLabErpTest_*) is allowed.");
    }

    /// <summary>Re-checks the database the open connection actually landed in (DB_NAME()), in case the name was aliased.</summary>
    private static async Task EnsureConnectedToLabDatabaseAsync(SqlConnection conn)
    {
        await using var cmd = new SqlCommand("SELECT DB_NAME()", conn);
        EnsureLabDatabaseName(await cmd.ExecuteScalarAsync() as string);
    }

    /// <summary>
    /// Runs an embedded script, splitting on lines that are exactly GO.
    /// Steps: read the resource, apply token replacements, split into batches, execute each.
    /// </summary>
    public static async Task RunScriptAsync(SqlConnection conn, string resource, params (string Token, string Value)[] replacements)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing embedded script {resource}");
        using var reader = new StreamReader(stream);
        var text = await reader.ReadToEndAsync();
        foreach (var (token, value) in replacements) text = text.Replace(token, value);
        var batch = new System.Text.StringBuilder();
        foreach (var line in text.Split('\n'))
        {
            if (line.Trim().Equals("GO", StringComparison.OrdinalIgnoreCase)) { await Exec(conn, batch); }
            else batch.AppendLine(line.TrimEnd('\r'));
        }
        await Exec(conn, batch);
    }

    /// <summary>Executes and clears a pending batch when it is not blank.</summary>
    private static async Task Exec(SqlConnection conn, System.Text.StringBuilder batch)
    {
        var sql = batch.ToString(); batch.Clear();
        if (string.IsNullOrWhiteSpace(sql)) return;
        await using var cmd = new SqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Bulk-copies rows into a table keeping the generated key values.
    /// Steps: build a DataTable from the column projections, map columns by name, write inside the transaction.
    /// </summary>
    private static async Task Load<T>(SqlConnection conn, SqlTransaction tx, string table, List<T> rows,
        params (string Name, Type Type, Func<T, object?> Get)[] cols)
    {
        var dt = new DataTable();
        foreach (var c in cols) dt.Columns.Add(c.Name, c.Type);
        foreach (var r in rows) dt.Rows.Add(cols.Select(c => c.Get(r) ?? DBNull.Value).ToArray());
        using var bulk = new SqlBulkCopy(conn, SqlBulkCopyOptions.KeepIdentity, tx) { DestinationTableName = table };
        foreach (var c in cols) bulk.ColumnMappings.Add(c.Name, c.Name);
        await bulk.WriteToServerAsync(dt);
    }
}
