// File: ExtrasSeedTests.cs. Tests of the phase 2 ERP seed additions: the base data set is unchanged (pinned checksum), the lab extras
// (partial, foreign-currency and multi-page purchase orders) are deterministic and only add rows, and loading them is idempotent and
// tops up a database that was seeded before the extras existed.
using AgentPlatform.DemoLab.ErpDb;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.DemoLab.Tests;

/// <summary>Seed extras tests.</summary>
[Collection("sql")]
public class ExtrasSeedTests
{
    private readonly SqlFixture _sql;

    /// <summary>Receives the shared fixture.</summary>
    public ExtrasSeedTests(SqlFixture sql) => _sql = sql;

    /// <summary>The base data set must never change: its checksum for the default seed is pinned (phase 1 data, as seeded on the owner's lab).</summary>
    [Fact]
    public void BaseDataSet_ChecksumIsPinned() =>
        Assert.StartsWith("96173A2E4144237511E915D4", ErpDataGenerator.Generate().Checksum()); // first 24 hex characters of the SHA-256

    /// <summary>The extras are deterministic for a seed and differ for another seed.</summary>
    [Fact]
    public void Extras_AreDeterministic()
    {
        Assert.Equal(ErpDataGenerator.GenerateLabExtras(5).Checksum(), ErpDataGenerator.GenerateLabExtras(5).Checksum());
        Assert.NotEqual(ErpDataGenerator.GenerateLabExtras(5).Checksum(), ErpDataGenerator.GenerateLabExtras(6).Checksum());
    }

    /// <summary>The extras have the documented shape and never collide with base ids or numbers.</summary>
    [Fact]
    public void Extras_HaveTheDocumentedShape_AndOnlyAddRows()
    {
        var b = ErpDataGenerator.Generate();
        var x = ErpDataGenerator.GenerateLabExtras();
        Assert.Empty(x.Vendors);
        Assert.Empty(x.Invoices);
        Assert.Equal(16, x.PurchaseOrders.Count);
        Assert.Empty(x.PurchaseOrders.Select(p => p.PoId).Intersect(b.PurchaseOrders.Select(p => p.PoId)));
        Assert.Empty(x.PurchaseOrders.Select(p => p.PoNumber).Intersect(b.PurchaseOrders.Select(p => p.PoNumber)));
        Assert.Empty(x.PoLines.Select(l => l.PoLineId).Intersect(b.PoLines.Select(l => l.PoLineId)));
        Assert.Empty(x.Receipts.Select(r => r.ReceiptId).Intersect(b.Receipts.Select(r => r.ReceiptId)));
        Assert.Empty(x.Receipts.Select(r => r.ReceiptNo).Intersect(b.Receipts.Select(r => r.ReceiptNo)));
        Assert.Empty(x.ReceiptLines.Select(r => r.ReceiptLineId).Intersect(b.ReceiptLines.Select(r => r.ReceiptLineId)));
        Assert.All(x.PurchaseOrders, p => Assert.True(ErpDataGenerator.IsExtraPo(p.PoNumber)));
        Assert.All(b.PurchaseOrders, p => Assert.False(ErpDataGenerator.IsExtraPo(p.PoNumber)));
        var vendors = b.Vendors.ToDictionary(v => v.VendorId);
        Assert.All(x.PurchaseOrders, p => Assert.Equal("Active", vendors[p.VendorId].Status));

        var partial = x.PurchaseOrders.Where(p => p.PoNumber.StartsWith(ErpDataGenerator.PartialPoPrefix)).ToList();
        Assert.Equal(8, partial.Count);
        foreach (var po in partial)
        {
            Assert.Equal("PartiallyReceived", po.Status);
            Assert.Equal(3, x.Receipts.Count(r => r.PoId == po.PoId));
            var lines = x.PoLines.Where(l => l.PoId == po.PoId).ToList();
            Assert.Equal(3, lines.Count);
            foreach (var l in lines)
            {
                var got = x.ReceiptLines.Where(r => r.PoLineId == l.PoLineId).Sum(r => r.QtyReceived);
                Assert.InRange(got, 1, l.QtyOrdered - 1);
            }
        }
        var foreign = x.PurchaseOrders.Where(p => p.PoNumber.StartsWith(ErpDataGenerator.ForeignPoPrefix)).ToList();
        Assert.Equal(4, foreign.Count);
        Assert.All(foreign, p => { Assert.Equal("USD", p.Currency); Assert.NotEqual("USD", vendors[p.VendorId].Currency); Assert.Equal("Closed", p.Status); });
        var multi = x.PurchaseOrders.Where(p => p.PoNumber.StartsWith(ErpDataGenerator.MultiPagePoPrefix)).ToList();
        Assert.Equal(4, multi.Count);
        foreach (var po in multi)
        {
            var lines = x.PoLines.Where(l => l.PoId == po.PoId).ToList();
            Assert.Equal(18, lines.Count);
            Assert.Equal(18, lines.Select(l => l.ItemCode).Distinct().Count());
            Assert.All(lines, l => Assert.Equal(l.QtyOrdered, x.ReceiptLines.Where(r => r.PoLineId == l.PoLineId).Sum(r => r.QtyReceived)));
        }
    }

    /// <summary>Seeding twice loads nothing the second time; deleting only the extras and seeding again restores them, leaving the base rows untouched.</summary>
    [SkippableFact]
    public async Task Extras_AreIdempotent_AndTopUpAnOlderDatabase()
    {
        Skip.IfNot(_sql.Available, _sql.SkipReason);
        var name = await SqlFixture.CreateDatabaseAsync();
        try
        {
            var cs = SqlFixture.ConnectionFor(name);
            Assert.True(await ErpSeeder.SeedAsync(cs, reset: false));
            Assert.False(await ErpSeeder.SeedAsync(cs, reset: false));
            var full = await Fingerprint(cs);
            var baseOnly = await Fingerprint(cs, baseOnly: true);

            // Simulate a lab seeded before the extras existed: remove them (children first).
            await using (var conn = new SqlConnection(cs))
            {
                await conn.OpenAsync();
                foreach (var sql in new[]
                {
                    "DELETE FROM erp.GoodsReceiptLines WHERE ReceiptId IN (SELECT ReceiptId FROM erp.GoodsReceipts WHERE PoId IN (SELECT PoId FROM erp.PurchaseOrders WHERE PoNumber LIKE 'PO-3%'))",
                    "DELETE FROM erp.GoodsReceipts WHERE PoId IN (SELECT PoId FROM erp.PurchaseOrders WHERE PoNumber LIKE 'PO-3%')",
                    "DELETE FROM erp.PurchaseOrderLines WHERE PoId IN (SELECT PoId FROM erp.PurchaseOrders WHERE PoNumber LIKE 'PO-3%')",
                    "DELETE FROM erp.PurchaseOrders WHERE PoNumber LIKE 'PO-3%'",
                })
                    await new SqlCommand(sql, conn).ExecuteNonQueryAsync();
            }
            Assert.Equal(baseOnly, await Fingerprint(cs));   // only the extras were removed
            Assert.True(await ErpSeeder.SeedAsync(cs, reset: false)); // tops up
            Assert.Equal(full, await Fingerprint(cs));
            Assert.False(await ErpSeeder.SeedAsync(cs, reset: false));
            Assert.Equal(baseOnly, await Fingerprint(cs, baseOnly: true)); // base rows never changed
            Assert.True(await ErpSeeder.SeedAsync(cs, reset: true));
            Assert.Equal(full, await Fingerprint(cs));
        }
        finally { await SqlFixture.DropDatabaseAsync(name); }
    }

    /// <summary>The ap.ApprovedPayments table exists after seeding with the documented columns and a unique idempotency key.</summary>
    [SkippableFact]
    public async Task PaymentsTable_ExistsWithTheDocumentedColumns()
    {
        Skip.IfNot(_sql.Available, _sql.SkipReason);
        await using var conn = new SqlConnection(_sql.ConnectionString);
        await conn.OpenAsync();
        var cols = new List<string>();
        await using (var r = await new SqlCommand("SELECT name FROM sys.columns WHERE object_id = OBJECT_ID('ap.ApprovedPayments') ORDER BY column_id", conn).ExecuteReaderAsync())
            while (await r.ReadAsync()) cols.Add(r.GetString(0));
        Assert.Equal(new[] { "PaymentId", "InvoiceNumber", "VendorCode", "PoNumber", "Amount", "Currency", "Decision", "DecidedBy", "DecidedAtUtc", "RunId", "IdempotencyKey", "RecordedAtUtc" }, cols);
        var unique = (int)(await new SqlCommand(@"SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('ap.ApprovedPayments') AND is_unique = 1 AND name = 'UQ_ap_ApprovedPayments_Idempotency'", conn).ExecuteScalarAsync())!;
        Assert.Equal(1, unique);
    }

    /// <summary>Row counts and a content checksum across the lab tables, as one string; baseOnly leaves out the extras (PO-3xxxxx and what hangs off them).</summary>
    private static async Task<string> Fingerprint(string cs, bool baseOnly = false)
    {
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var parts = new List<string>();
        var queries = new Dictionary<string, string>
        {
            ["Vendors"] = "SELECT COUNT(*), COALESCE(CHECKSUM_AGG(BINARY_CHECKSUM(*)), 0) FROM erp.Vendors",
            ["PurchaseOrders"] = "SELECT COUNT(*), COALESCE(CHECKSUM_AGG(BINARY_CHECKSUM(*)), 0) FROM erp.PurchaseOrders",
            ["PurchaseOrderLines"] = "SELECT COUNT(*), COALESCE(CHECKSUM_AGG(BINARY_CHECKSUM(*)), 0) FROM erp.PurchaseOrderLines",
            ["GoodsReceipts"] = "SELECT COUNT(*), COALESCE(CHECKSUM_AGG(BINARY_CHECKSUM(*)), 0) FROM erp.GoodsReceipts",
            ["GoodsReceiptLines"] = "SELECT COUNT(*), COALESCE(CHECKSUM_AGG(BINARY_CHECKSUM(*)), 0) FROM erp.GoodsReceiptLines",
            ["Invoices"] = "SELECT COUNT(*), COALESCE(CHECKSUM_AGG(BINARY_CHECKSUM(*)), 0) FROM erp.Invoices",
        };
        if (baseOnly)
        {
            queries["PurchaseOrders"] = "SELECT COUNT(*), COALESCE(CHECKSUM_AGG(BINARY_CHECKSUM(*)), 0) FROM erp.PurchaseOrders WHERE PoNumber NOT LIKE 'PO-3%'";
            queries["PurchaseOrderLines"] = "SELECT COUNT(*), COALESCE(CHECKSUM_AGG(BINARY_CHECKSUM(*)), 0) FROM erp.PurchaseOrderLines WHERE PoId IN (SELECT PoId FROM erp.PurchaseOrders WHERE PoNumber NOT LIKE 'PO-3%')";
            queries["GoodsReceipts"] = "SELECT COUNT(*), COALESCE(CHECKSUM_AGG(BINARY_CHECKSUM(*)), 0) FROM erp.GoodsReceipts WHERE PoId IN (SELECT PoId FROM erp.PurchaseOrders WHERE PoNumber NOT LIKE 'PO-3%')";
            queries["GoodsReceiptLines"] = "SELECT COUNT(*), COALESCE(CHECKSUM_AGG(BINARY_CHECKSUM(*)), 0) FROM erp.GoodsReceiptLines WHERE ReceiptId IN (SELECT ReceiptId FROM erp.GoodsReceipts WHERE PoId IN (SELECT PoId FROM erp.PurchaseOrders WHERE PoNumber NOT LIKE 'PO-3%'))";
        }
        foreach (var (table, sql) in queries)
        {
            await using var r = await new SqlCommand(sql, conn).ExecuteReaderAsync();
            await r.ReadAsync();
            parts.Add($"{table}:{r.GetInt32(0)}:{r.GetInt32(1)}");
        }
        return string.Join("|", parts);
    }
}
