// File: SeedTests.cs. Tests of the deterministic ERP data set: shape, determinism and reseeding with --reset.
using AgentPlatform.DemoLab.ErpDb;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.DemoLab.Tests;

/// <summary>Seed generator and seeder tests.</summary>
[Collection("sql")]
public class SeedTests
{
    private readonly SqlFixture _sql;

    /// <summary>Receives the shared fixture.</summary>
    public SeedTests(SqlFixture sql) => _sql = sql;

    /// <summary>The generated data has the documented shape (counts, status mix, blocked vendors, line counts).</summary>
    [Fact]
    public void DataSet_HasTheDocumentedShape()
    {
        var d = ErpDataGenerator.Generate();
        Assert.Equal(40, d.Vendors.Count);
        Assert.Equal(2, d.Vendors.Count(v => v.Status == "Blocked"));
        Assert.Equal(150, d.PurchaseOrders.Count);
        Assert.Equal(45, d.PurchaseOrders.Count(p => p.Status == "Closed"));
        Assert.Equal(52, d.PurchaseOrders.Count(p => p.Status == "PartiallyReceived"));
        Assert.Equal(53, d.PurchaseOrders.Count(p => p.Status == "Open"));
        Assert.Equal(25, d.Invoices.Count);
        Assert.All(d.PurchaseOrders, p => Assert.InRange(d.PoLines.Count(l => l.PoId == p.PoId), 1, 8));
        Assert.DoesNotContain(d.Receipts, r => d.PurchaseOrders.First(p => p.PoId == r.PoId).Status == "Open");
        Assert.Equal(d.Vendors.Count, d.Vendors.Select(v => v.Code).Distinct().Count());
        Assert.Equal(d.Invoices.Count, d.Invoices.Select(i => (i.VendorId, i.InvoiceNumber)).Distinct().Count());
        // Closed purchase orders are fully received; partial ones are not.
        foreach (var po in d.PurchaseOrders.Where(p => p.Status != "Open"))
            foreach (var l in d.PoLines.Where(x => x.PoId == po.PoId))
            {
                var got = d.ReceiptLines.Where(r => r.PoLineId == l.PoLineId).Sum(r => r.QtyReceived);
                if (po.Status == "Closed") Assert.Equal(l.QtyOrdered, got); else Assert.True(got < l.QtyOrdered);
            }
    }

    /// <summary>The same seed gives the identical checksum; a different seed does not.</summary>
    [Fact]
    public void Generate_IsDeterministic()
    {
        Assert.Equal(ErpDataGenerator.Generate(5).Checksum(), ErpDataGenerator.Generate(5).Checksum());
        Assert.NotEqual(ErpDataGenerator.Generate(5).Checksum(), ErpDataGenerator.Generate(6).Checksum());
    }

    /// <summary>The seeded database has the generated counts, and reseeding after a reset yields identical content.</summary>
    [SkippableFact]
    public async Task Seed_ThenResetAndReseed_GivesIdenticalRowsAndChecksum()
    {
        Skip.IfNot(_sql.Available, _sql.SkipReason);
        var name = await SqlFixture.CreateDatabaseAsync();
        try
        {
            var cs = SqlFixture.ConnectionFor(name);
            Assert.True(await ErpSeeder.SeedAsync(cs, reset: false));
            Assert.False(await ErpSeeder.SeedAsync(cs, reset: false)); // idempotent: second run loads nothing
            var first = await Fingerprint(cs);
            Assert.True(await ErpSeeder.SeedAsync(cs, reset: true));
            var second = await Fingerprint(cs);
            Assert.Equal(first, second);
            Assert.StartsWith("40,166,", first); // 150 base purchase orders plus 16 lab extras
        }
        finally { await SqlFixture.DropDatabaseAsync(name); }
    }

    /// <summary>Row counts and a content checksum across all lab tables, as one string.</summary>
    private static async Task<string> Fingerprint(string cs)
    {
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var parts = new List<string>();
        foreach (var t in new[] { "Vendors", "PurchaseOrders", "PurchaseOrderLines", "GoodsReceipts", "GoodsReceiptLines", "Invoices" })
        {
            await using var cmd = new SqlCommand($"SELECT COUNT(*), COALESCE(CHECKSUM_AGG(BINARY_CHECKSUM(*)), 0) FROM erp.{t}", conn);
            await using var r = await cmd.ExecuteReaderAsync();
            await r.ReadAsync();
            parts.Add($"{r.GetInt32(0)}:{r.GetInt32(1)}");
        }
        return string.Join(",", parts.Select(p => p.Split(':')[0])) + "|" + string.Join(",", parts.Select(p => p.Split(':')[1]));
    }
}
