// File: ErpApiTests.cs. Tests of the mock ERP REST API through WebApplicationFactory against the seeded test database:
// authentication, endpoints, 404s, problem+json errors and OpenAPI route coverage; plus start-up refusals.
using System.Net;
using System.Text.Json;
using AgentPlatform.DemoLab.ErpApi;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.DemoLab.Tests;

/// <summary>ERP API tests.</summary>
[Collection("sql")]
public class ErpApiTests
{
    private const string Key = "test-only-api-key-0123456789";
    private readonly SqlFixture _sql;

    /// <summary>Receives the shared fixture.</summary>
    public ErpApiTests(SqlFixture sql) => _sql = sql;

    /// <summary>Builds a factory with the test key and connection (and optional environment).</summary>
    private static WebApplicationFactory<ErpApiAssemblyMarker> Factory(string? key, string? connection, string? environment = null) =>
        new WebApplicationFactory<ErpApiAssemblyMarker>().WithWebHostBuilder(b =>
        {
            if (environment is not null) b.UseEnvironment(environment);
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DEMOLAB_ERP_API_KEY"] = key, ["DEMOLAB_ERP_CONNECTION"] = connection,
            }));
        });

    /// <summary>Creates a client carrying the API key header.</summary>
    private HttpClient AuthedClient(WebApplicationFactory<ErpApiAssemblyMarker> f)
    {
        var c = f.CreateClient();
        c.DefaultRequestHeaders.Add("X-Api-Key", Key);
        return c;
    }

    /// <summary>Gets and parses JSON from a path.</summary>
    private static async Task<(HttpStatusCode Status, JsonElement Body, string? ContentType)> GetJson(HttpClient c, string path)
    {
        var r = await c.GetAsync(path);
        var text = await r.Content.ReadAsStringAsync();
        return (r.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone(), r.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>The API refuses to start without an API key.</summary>
    [Fact]
    public void Startup_WithoutApiKey_Fails() =>
        Assert.ThrowsAny<Exception>(() => Factory(null, "Server=x", null).CreateClient());

    /// <summary>The API refuses to start without a connection string.</summary>
    [Fact]
    public void Startup_WithoutConnection_Fails() =>
        Assert.ThrowsAny<Exception>(() => Factory(Key, null, null).CreateClient());

    /// <summary>The API refuses to start in Production.</summary>
    [Fact]
    public void Startup_InProduction_Fails() =>
        Assert.ThrowsAny<Exception>(() => Factory(Key, "Server=x", "Production").CreateClient());

    /// <summary>Health is anonymous; everything else needs the key; the OpenAPI document is anonymous.</summary>
    [SkippableFact]
    public async Task Auth_IsEnforced()
    {
        Skip.IfNot(_sql.Available, _sql.SkipReason);
        await using var f = Factory(Key, _sql.ConnectionString);
        var anon = f.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/api/v1/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/openapi.json")).StatusCode);
        var denied = await anon.GetAsync("/api/v1/vendors");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal("application/problem+json", denied.Content.Headers.ContentType?.MediaType);
        anon.DefaultRequestHeaders.Add("X-Api-Key", "wrong-key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/vendors/V1001")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AuthedClient(f).GetAsync("/api/v1/vendors/V1001")).StatusCode);
    }

    /// <summary>Vendor listing pages, searches and returns one vendor with bank details; unknown codes give a 404 problem.</summary>
    [SkippableFact]
    public async Task Vendors_ListSearchAndGet()
    {
        Skip.IfNot(_sql.Available, _sql.SkipReason);
        await using var f = Factory(Key, _sql.ConnectionString);
        var c = AuthedClient(f);
        var (st, page, _) = await GetJson(c, "/api/v1/vendors?pageSize=10&page=2");
        Assert.Equal(HttpStatusCode.OK, st);
        Assert.Equal(40, page.GetProperty("total").GetInt32());
        Assert.Equal(10, page.GetProperty("items").GetArrayLength());
        Assert.Equal("V1011", page.GetProperty("items")[0].GetProperty("code").GetString());

        var (_, found, _) = await GetJson(c, "/api/v1/vendors?q=V1001");
        Assert.Equal("V1001", found.GetProperty("items")[0].GetProperty("code").GetString());
        var (_, none, _) = await GetJson(c, "/api/v1/vendors?q=%25zzz_no_such");
        Assert.Equal(0, none.GetProperty("total").GetInt32());

        var (_, v, _) = await GetJson(c, "/api/v1/vendors/V1001");
        Assert.True(v.GetProperty("bank").TryGetProperty("bankName", out _));
        var (nf, problem, ct) = await GetJson(c, "/api/v1/vendors/NOPE");
        Assert.Equal(HttpStatusCode.NotFound, nf);
        Assert.Equal("application/problem+json", ct);
        Assert.False(problem.TryGetProperty("stackTrace", out _));
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/v1/vendors?pageSize=1000")).StatusCode);
    }

    /// <summary>Purchase order list filters, detail shows received quantities, receipts and lookups behave.</summary>
    [SkippableFact]
    public async Task PurchaseOrders_Receipts_AndInvoiceLookup()
    {
        Skip.IfNot(_sql.Available, _sql.SkipReason);
        await using var f = Factory(Key, _sql.ConnectionString);
        var c = AuthedClient(f);
        var (_, closed, _) = await GetJson(c, "/api/v1/purchase-orders?status=Closed&pageSize=100");
        Assert.Equal(53, closed.GetProperty("total").GetInt32()); // 45 base plus 8 lab extras (foreign currency, multi-page)
        var poNumber = closed.GetProperty("items")[0].GetProperty("poNumber").GetString()!;
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/v1/purchase-orders?status=Bogus")).StatusCode);
        var vendor = closed.GetProperty("items")[0].GetProperty("vendorCode").GetString()!;
        var (_, byVendor, _) = await GetJson(c, $"/api/v1/purchase-orders?vendor={vendor}&pageSize=100");
        Assert.All(byVendor.GetProperty("items").EnumerateArray(), i => Assert.Equal(vendor, i.GetProperty("vendorCode").GetString()));

        var (st, po, _) = await GetJson(c, $"/api/v1/purchase-orders/{poNumber}");
        Assert.Equal(HttpStatusCode.OK, st);
        Assert.All(po.GetProperty("lines").EnumerateArray(),
            l => Assert.Equal(l.GetProperty("qtyOrdered").GetDecimal(), l.GetProperty("qtyReceived").GetDecimal()));

        var (_, receipts, _) = await GetJson(c, $"/api/v1/purchase-orders/{poNumber}/receipts");
        Assert.True(receipts.GetArrayLength() >= 1);
        var receiptNo = receipts[0].GetProperty("receiptNo").GetString()!;
        var (rs, receipt, _) = await GetJson(c, $"/api/v1/receipts/{receiptNo}");
        Assert.Equal(HttpStatusCode.OK, rs);
        Assert.Equal(poNumber, receipt.GetProperty("poNumber").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/v1/receipts/GR-000")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/v1/purchase-orders/PO-000/receipts")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/v1/purchase-orders/PO-000")).StatusCode);

        var existing = ErpDb.ErpDataGenerator.Generate().Invoices[0];
        var data = ErpDb.ErpDataGenerator.Generate();
        var vCode = data.Vendors.First(v => v.VendorId == existing.VendorId).Code;
        var (ls, inv, _) = await GetJson(c, $"/api/v1/invoices/lookup?vendor={vCode}&number={existing.InvoiceNumber}");
        Assert.Equal(HttpStatusCode.OK, ls);
        Assert.Equal(existing.Amount, inv.GetProperty("amount").GetDecimal());
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/v1/invoices/lookup?vendor={vCode}&number=NOPE-1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/v1/invoices/lookup?vendor=V1001")).StatusCode);
    }

    /// <summary>The OpenAPI document parses, declares the apiKey scheme, and lists every mapped /api/v1 route.</summary>
    [SkippableFact]
    public async Task OpenApi_CoversEveryRoute()
    {
        Skip.IfNot(_sql.Available, _sql.SkipReason);
        await using var f = Factory(Key, _sql.ConnectionString);
        var (st, doc, _) = await GetJson(f.CreateClient(), "/openapi.json");
        Assert.Equal(HttpStatusCode.OK, st);
        Assert.StartsWith("3.", doc.GetProperty("openapi").GetString());
        Assert.Equal("X-Api-Key", doc.GetProperty("components").GetProperty("securitySchemes").GetProperty("apiKey").GetProperty("name").GetString());
        var documented = doc.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToHashSet();
        var mapped = f.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText!).Where(t => t.StartsWith("/api/v1")).ToHashSet();
        Assert.NotEmpty(mapped);
        Assert.Equal(mapped.OrderBy(x => x), documented.OrderBy(x => x));
        Assert.Equal(mapped.OrderBy(x => x), OpenApiDocument.Paths.OrderBy(x => x));
        foreach (var path in doc.GetProperty("paths").EnumerateObject())
            Assert.True(path.Value.GetProperty("get").GetProperty("responses").TryGetProperty("200", out _), path.Name);
    }
}
