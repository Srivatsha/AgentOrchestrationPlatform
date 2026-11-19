// File: PaymentsSinkTests.cs. Tests of the approved-payments sink: the restricted writer login can INSERT and SELECT ap.ApprovedPayments and
// nothing else (no erp.* access, no UPDATE or DELETE), the idempotency key is unique, the ERP API exposes the payments read-only, and the
// scorer can read the table. Every SQL-backed test uses its own throwaway DemoLabErpTest_* database and a throwaway test-suffixed login, never
// the lab's real demolab_payments_writer login.
using System.Net;
using System.Text.Json;
using AgentPlatform.DemoLab.ErpApi;
using AgentPlatform.DemoLab.ErpDb;
using AgentPlatform.DemoLab.InvoiceGenerator;
using AgentPlatform.DemoLab.Scoring;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AgentPlatform.DemoLab.Tests;

/// <summary>Payments sink tests.</summary>
[Collection("sql")]
public class PaymentsSinkTests
{
    private const string Insert = @"INSERT INTO ap.ApprovedPayments (InvoiceNumber, VendorCode, PoNumber, Amount, Currency, Decision, DecidedBy, DecidedAtUtc, RunId, IdempotencyKey)
        VALUES (@inv, @v, @po, @amt, @cur, @dec, @by, SYSUTCDATETIME(), @run, @key)";

    private readonly SqlFixture _sql;

    /// <summary>Receives the shared fixture.</summary>
    public PaymentsSinkTests(SqlFixture sql) => _sql = sql;

    /// <summary>Inserts one payment row over the given connection.</summary>
    private static async Task InsertPaymentAsync(SqlConnection conn, string invoice, string vendor, string key, string decision = "auto_approved", string? po = "PO-100001", decimal amount = 100.50m)
    {
        await using var cmd = new SqlCommand(Insert, conn);
        cmd.Parameters.AddWithValue("@inv", invoice); cmd.Parameters.AddWithValue("@v", vendor); cmd.Parameters.AddWithValue("@po", (object?)po ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@amt", amount); cmd.Parameters.AddWithValue("@cur", "USD"); cmd.Parameters.AddWithValue("@dec", decision);
        cmd.Parameters.AddWithValue("@by", "validator"); cmd.Parameters.AddWithValue("@run", "run-1"); cmd.Parameters.AddWithValue("@key", key);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Runs a statement and returns the SQL error number it failed with, or 0 when it succeeded.</summary>
    private static async Task<int> ErrorOf(SqlConnection conn, string sql)
    {
        try { await using var cmd = new SqlCommand(sql, conn); await cmd.ExecuteNonQueryAsync(); return 0; }
        catch (SqlException ex) { return ex.Number; }
    }

    /// <summary>The login name and password guards refuse bad input before any connection is made.</summary>
    [Fact]
    public async Task WriterLogin_RefusesBadNamesPasswordsAndDatabases()
    {
        const string cs = "Server=.;Database=DemoLabErpTest_abc;Integrated Security=true;TrustServerCertificate=true";
        await Assert.ThrowsAsync<ArgumentException>(() => ErpSeeder.CreatePaymentsWriterLoginAsync(cs, "a-long-enough-password-1", "sa"));
        await Assert.ThrowsAsync<ArgumentException>(() => ErpSeeder.CreatePaymentsWriterLoginAsync(cs, "a-long-enough-password-1", "demolab_payments_writer_test_UPPER"));
        await Assert.ThrowsAsync<ArgumentException>(() => ErpSeeder.CreatePaymentsWriterLoginAsync(cs, "short"));
        await Assert.ThrowsAsync<ArgumentException>(() => ErpSeeder.CreatePaymentsWriterLoginAsync(cs, "has'quote-in-the-password"));
        foreach (var db in new[] { "AgentPlatformDev", "master", "AgentPlatformOwnerTest", "" })
            await Assert.ThrowsAsync<InvalidOperationException>(() => ErpSeeder.CreatePaymentsWriterLoginAsync(
                $"Server=.;Database={db};Integrated Security=true;TrustServerCertificate=true", "a-long-enough-password-1"));
    }

    /// <summary>The generated local secrets include the payments writer password and keep other keys that scripts appended.</summary>
    [Fact]
    public void LocalSecrets_AddsWriterPassword_AndKeepsOtherKeys()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "demolab-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var local = Directory.CreateDirectory(Path.Combine(root, ".local")).FullName;
            File.WriteAllLines(Path.Combine(local, "demolab.env"), new[]
            {
                "DEMOLAB_READER_PASSWORD=reader-secret-0001", "DEMOLAB_ERP_API_KEY=api-key-0001", "DEMOLAB_PORTAL_PASSWORD=portal-0001", "DEMOLAB_MAIL_PASSWORD=mail-0001",
            });
            var path = LocalSecrets.EnsureFile(root);
            var values = LocalSecrets.Read(path);
            Assert.Equal("reader-secret-0001", values["DEMOLAB_READER_PASSWORD"]);
            Assert.Equal("mail-0001", values["DEMOLAB_MAIL_PASSWORD"]);
            Assert.True(values["DEMOLAB_PAYMENTS_WRITER_PASSWORD"].Length >= 12);
            var again = LocalSecrets.Read(LocalSecrets.EnsureFile(root));
            Assert.Equal(values["DEMOLAB_PAYMENTS_WRITER_PASSWORD"], again["DEMOLAB_PAYMENTS_WRITER_PASSWORD"]); // stable on re-run
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>
    /// Logs in as the payments writer (a throwaway login created by the same script) and proves it can INSERT and SELECT the payments table but
    /// cannot read or change erp.*, UPDATE or DELETE payments; the idempotency key is unique and the decision is constrained.
    /// </summary>
    [SkippableFact]
    public async Task PaymentsWriter_CanOnlyInsertAndSelectThePaymentsTable()
    {
        Skip.IfNot(_sql.Available, _sql.SkipReason);
        var name = await SqlFixture.CreateDatabaseAsync();
        var login = "demolab_payments_writer_test_" + Guid.NewGuid().ToString("N")[..10];
        var password = "Wr1ter-" + LocalSecrets.Random(20);
        var created = false;
        try
        {
            var admin = SqlFixture.ConnectionFor(name);
            await ErpSeeder.SeedAsync(admin, reset: false);
            try { await ErpSeeder.CreatePaymentsWriterLoginAsync(admin, password, login); created = true; }
            catch (SqlException ex) when (ex.Number is 15247 or 15151 or 262) { Skip.If(true, "The test account may not create SQL logins on this server: " + ex.Message); }

            var writerCs = $"Server={SqlFixture.Server};Database={name};User Id={login};Password={password};TrustServerCertificate=true;Connect Timeout=8";
            await using var w = new SqlConnection(writerCs);
            try { await w.OpenAsync(); }
            catch (SqlException ex) when (ex.Number == 18456) { Skip.If(true, "This SQL Server does not accept SQL authentication (mixed mode is off): " + ex.Message); }

            // Allowed: INSERT and SELECT on ap.ApprovedPayments.
            await InsertPaymentAsync(w, "INV-W-1", "V1001", "key-1");
            await InsertPaymentAsync(w, "INV-W-2", "V1001", "key-2", decision: "approved_after_review", po: null);
            Assert.Equal(2, (int)(await new SqlCommand("SELECT COUNT(*) FROM ap.ApprovedPayments", w).ExecuteScalarAsync())!);

            // Constraints: unique idempotency key (2627), allowed decisions only (547).
            await Assert.ThrowsAsync<SqlException>(() => InsertPaymentAsync(w, "INV-W-3", "V1001", "key-1"));
            Assert.Equal(547, (await Assert.ThrowsAsync<SqlException>(() => InsertPaymentAsync(w, "INV-W-4", "V1001", "key-4", decision: "paid"))).Number);

            // Denied: no UPDATE or DELETE on the payments table (229 = permission denied).
            Assert.Equal(229, await ErrorOf(w, "UPDATE ap.ApprovedPayments SET Amount = 1"));
            Assert.Equal(229, await ErrorOf(w, "DELETE FROM ap.ApprovedPayments"));
            Assert.NotEqual(0, await ErrorOf(w, "TRUNCATE TABLE ap.ApprovedPayments"));
            Assert.NotEqual(0, await ErrorOf(w, "DROP TABLE ap.ApprovedPayments"));
            Assert.Equal(2, (int)(await new SqlCommand("SELECT COUNT(*) FROM ap.ApprovedPayments", w).ExecuteScalarAsync())!); // nothing changed

            // Denied: another table in schema ap is not writable or readable (the grant is on the payments table only).
            await using (var adminConn = new SqlConnection(admin))
            {
                await adminConn.OpenAsync();
                await new SqlCommand("CREATE TABLE ap.OtherTable (Id INT NOT NULL)", adminConn).ExecuteNonQueryAsync();
            }
            Assert.Equal(229, await ErrorOf(w, "INSERT INTO ap.OtherTable (Id) VALUES (1)"));
            Assert.Equal(229, await ErrorOf(w, "SELECT COUNT(*) FROM ap.OtherTable"));

            // Denied: no access of any kind to the ERP tables.
            Assert.Equal(229, await ErrorOf(w, "SELECT COUNT(*) FROM erp.Vendors"));
            Assert.Equal(229, await ErrorOf(w, "SELECT TOP 1 * FROM erp.PurchaseOrders"));
            Assert.Equal(229, await ErrorOf(w, "SELECT TOP 1 * FROM erp.Invoices"));
            Assert.Equal(229, await ErrorOf(w, "INSERT INTO erp.Invoices (InvoiceId, VendorId, InvoiceNumber, PoId, InvoiceDate, Amount, Currency, Status) VALUES (9999, 1, 'X', NULL, '2026-01-01', 1, 'USD', 'Posted')"));
            Assert.Equal(229, await ErrorOf(w, "UPDATE erp.Vendors SET Name = 'x'"));
            Assert.Equal(229, await ErrorOf(w, "DELETE FROM erp.Invoices"));

            // The admin sees both rows and an intact ERP.
            await using var a = new SqlConnection(admin);
            await a.OpenAsync();
            Assert.Equal(2, (int)(await new SqlCommand("SELECT COUNT(*) FROM ap.ApprovedPayments", a).ExecuteScalarAsync())!);
            Assert.Equal(40, (int)(await new SqlCommand("SELECT COUNT(*) FROM erp.Vendors", a).ExecuteScalarAsync())!);
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await SqlFixture.DropDatabaseAsync(name);
            if (created)
            {
                await using var master = new SqlConnection(SqlFixture.ConnectionFor("master"));
                await master.OpenAsync();
                await new SqlCommand($"IF SUSER_ID(N'{login}') IS NOT NULL DROP LOGIN [{login}]", master).ExecuteNonQueryAsync();
            }
        }
    }

    /// <summary>The ERP API lists payments and gets one by key (reader path), pages and filters, returns 404 and 400 as problems, and exposes no write route.</summary>
    [SkippableFact]
    public async Task ErpApi_ReadsPayments_AndHasNoWriteRoute()
    {
        Skip.IfNot(_sql.Available, _sql.SkipReason);
        var name = await SqlFixture.CreateDatabaseAsync();
        try
        {
            var admin = SqlFixture.ConnectionFor(name);
            await ErpSeeder.SeedAsync(admin, reset: false);
            await using (var conn = new SqlConnection(admin))
            {
                await conn.OpenAsync();
                await InsertPaymentAsync(conn, "INV-A-1", "V1001", "idem-1");
                await InsertPaymentAsync(conn, "INV-A-2", "V1002", "idem-2", decision: "approved_after_review", po: null, amount: 55m);
                await InsertPaymentAsync(conn, "INV-A-3", "V1001", "idem-3");
            }
            await using var f = new WebApplicationFactory<ErpApiAssemblyMarker>().WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
                c.AddInMemoryCollection(new Dictionary<string, string?> { ["DEMOLAB_ERP_API_KEY"] = "test-only-api-key-0123456789", ["DEMOLAB_ERP_CONNECTION"] = admin })));
            var client = f.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/payments")).StatusCode);
            client.DefaultRequestHeaders.Add("X-Api-Key", "test-only-api-key-0123456789");

            async Task<JsonElement> Get(string path) => JsonDocument.Parse(await client.GetStringAsync(path)).RootElement.Clone();
            var all = await Get("/api/v1/payments");
            Assert.Equal(3, all.GetProperty("total").GetInt32());
            Assert.Equal("INV-A-1", all.GetProperty("items")[0].GetProperty("invoiceNumber").GetString());
            var byVendor = await Get("/api/v1/payments?vendor=V1001&pageSize=1&page=2");
            Assert.Equal(2, byVendor.GetProperty("total").GetInt32());
            Assert.Equal("INV-A-3", byVendor.GetProperty("items")[0].GetProperty("invoiceNumber").GetString());

            var one = await Get("/api/v1/payments/idem-2");
            Assert.Equal("approved_after_review", one.GetProperty("decision").GetString());
            Assert.Equal(55m, one.GetProperty("amount").GetDecimal());
            Assert.Equal(JsonValueKind.Null, one.GetProperty("poNumber").ValueKind);
            Assert.EndsWith("+00:00", one.GetProperty("decidedAt").GetString()); // UTC offset
            Assert.Equal("run-1", one.GetProperty("runId").GetString());
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/payments/nope")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/payments/" + new string('k', 101))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/payments?pageSize=0")).StatusCode);

            // Read-only: no write verbs on the payments routes.
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PostAsync("/api/v1/payments", new StringContent("{}"))).StatusCode);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.DeleteAsync("/api/v1/payments/idem-1")).StatusCode);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PutAsync("/api/v1/payments/idem-1", new StringContent("{}"))).StatusCode);
        }
        finally { await SqlFixture.DropDatabaseAsync(name); }
    }

    /// <summary>The scorer reads ap.ApprovedPayments: matches rows to the manifest, maps decisions to routes, and reports the rest as missing.</summary>
    [SkippableFact]
    public async Task Scorer_ReadsOutcomesFromThePaymentsTable()
    {
        Skip.IfNot(_sql.Available, _sql.SkipReason);
        var name = await SqlFixture.CreateDatabaseAsync();
        try
        {
            var admin = SqlFixture.ConnectionFor(name);
            await ErpSeeder.SeedAsync(admin, reset: false);
            var manifest = new List<ManifestEntry>
            {
                Entry("V1001_A.pdf", "V1001", "INV-P-1", "PO-100001", "clean", "auto_approve", 100.50m),
                Entry("V1002_B.pdf", "V1002", "INV-P-2", "PO-100002", "price_mismatch", "exception", 200m, "PRICE_MISMATCH"),
                Entry("V1003_C.pdf", "V1003", "INV-P-3", "PO-100003", "clean", "auto_approve", 300m),
            };
            await using (var conn = new SqlConnection(admin))
            {
                await conn.OpenAsync();
                await InsertPaymentAsync(conn, "INV-P-1", "V1001", "k1", amount: 100.50m);
                await InsertPaymentAsync(conn, "INV-P-2", "V1002", "k2", decision: "approved_after_review", po: "PO-100002", amount: 200m);
                await InsertPaymentAsync(conn, "INV-OTHER", "V1009", "k9");
            }
            var outcomes = await ScoringIo.LoadPaymentsAsync(admin, manifest);
            Assert.Equal(3, outcomes.Count);
            var s = OutcomeScorer.Score(manifest, outcomes);
            Assert.Equal(3, s.Expected); Assert.Equal(2, s.Found); Assert.Equal(1, s.Missing); Assert.Equal(1, s.Unexpected);
            Assert.Equal(new[] { "V1003_C.pdf" }, s.MissingInvoices);
            Assert.Equal(0.6667, s.RoutingAccuracy);          // clean correct, price mismatch (reviewed, so an exception route) correct, one missing
            Assert.Equal(0.5, s.TouchlessRate);               // one of two found was auto-approved
            Assert.Equal(0.6667, s.ExtractionFields["total"].Rate); // amount read for two of three
        }
        finally { await SqlFixture.DropDatabaseAsync(name); }
    }

    /// <summary>Builds a manifest entry for the payments scoring test.</summary>
    private static ManifestEntry Entry(string file, string vendor, string number, string po, string caseType, string outcome, decimal total, params string[] reasons) =>
        new(file, vendor, "Vendor " + vendor, number, po, "2026-10-01", "USD", total, 0m, total, caseType, outcome, reasons, "classic", "T",
            new[] { new ManifestLine("X-1", "Item", 1, total, total) });
}
