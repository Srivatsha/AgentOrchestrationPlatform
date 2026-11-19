// File: Program.cs. Mock ERP REST API for the AP demo lab: read-only endpoints under /api/v1, API-key authentication
// (header X-Api-Key), problem+json errors, OpenAPI at /openapi.json. Development only: refuses Production, refuses to
// start without an API key and a connection string. Config comes from environment variables or user secrets:
//   DEMOLAB_ERP_API_KEY, DEMOLAB_ERP_CONNECTION (read-only login), DEMOLAB_ERP_URL (default http://127.0.0.1:6610).
using AgentPlatform.DemoLab.ErpApi;
using AgentPlatform.DemoLab.Shared;
using Microsoft.AspNetCore.Http.Json;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddUserSecrets<ErpApiAssemblyMarker>(optional: true);
var configuredUrl = builder.Configuration["DEMOLAB_ERP_URL"] ?? "http://127.0.0.1:6610";
if (builder.Configuration["urls"] is null && builder.Configuration["ASPNETCORE_URLS"] is null) builder.WebHost.UseUrls(configuredUrl);
builder.Services.AddProblemDetails();
builder.Services.Configure<JsonOptions>(o => o.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase);

var app = builder.Build();
HostGuard.EnsureAllowedEnvironment(app.Environment.EnvironmentName, app.Configuration["DEMOLAB_ALLOW_NON_DEV"]);
var apiKey = app.Configuration["DEMOLAB_ERP_API_KEY"];
var connectionString = app.Configuration["DEMOLAB_ERP_CONNECTION"];
if (string.IsNullOrWhiteSpace(apiKey)) throw new InvalidOperationException("DEMOLAB_ERP_API_KEY is required (environment variable or user secrets).");
if (string.IsNullOrWhiteSpace(connectionString)) throw new InvalidOperationException("DEMOLAB_ERP_CONNECTION is required (environment variable or user secrets).");
var repo = new ErpRepository(connectionString);
var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("ErpApi");

// Errors become problem+json without detail or stack trace.
app.UseExceptionHandler(errorApp => errorApp.Run(async ctx =>
{
    ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await Results.Problem(title: "Internal server error", statusCode: 500).ExecuteAsync(ctx);
}));
app.UseStatusCodePages(async ctx =>
{
    if (ctx.HttpContext.Response.ContentType is null)
        await Results.Problem(statusCode: ctx.HttpContext.Response.StatusCode).ExecuteAsync(ctx.HttpContext);
});

// API key gate on /api/v1 except health. Constant-time comparison; failures are logged without the supplied key.
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path;
    if (path.StartsWithSegments("/api/v1") && !path.StartsWithSegments("/api/v1/health"))
    {
        if (!HostGuard.FixedTimeEquals(ctx.Request.Headers["X-Api-Key"].ToString(), apiKey))
        {
            log.LogWarning("Rejected request to {Path} from {Remote}: missing or invalid API key", path.Value, ctx.Connection.RemoteIpAddress);
            ctx.Response.StatusCode = 401;
            await Results.Problem(title: "Unauthorized", detail: "A valid X-Api-Key header is required.", statusCode: 401).ExecuteAsync(ctx);
            return;
        }
    }
    await next();
});

/// <summary>Reads paging parameters; returns null and a problem result when out of range.</summary>
static (int Page, int Size, IResult? Error) Paging(HttpRequest r)
{
    var page = int.TryParse(r.Query["page"], out var p) ? p : 1;
    var size = int.TryParse(r.Query["pageSize"], out var s) ? s : 25;
    if (page < 1 || size < 1 || size > 100) return (1, 25, Results.Problem(title: "Bad request", detail: "page must be >= 1 and pageSize between 1 and 100.", statusCode: 400));
    return (page, size, null);
}

var api = app.MapGroup("/api/v1");
api.MapGet("/health", async () => Results.Ok(new { status = "ok", database = await repo.PingAsync() ? "reachable" : "unreachable" }));

api.MapGet("/vendors", async (HttpRequest r, string? q) =>
{
    var (page, size, err) = Paging(r);
    return err ?? Results.Ok(await repo.ListVendorsAsync(q, page, size));
});
api.MapGet("/vendors/{code}", async (string code) =>
    await repo.GetVendorAsync(code) is { } v ? Results.Ok(v) : Results.Problem(title: "Vendor not found", statusCode: 404));

api.MapGet("/purchase-orders", async (HttpRequest r, string? vendor, string? status) =>
{
    var (page, size, err) = Paging(r);
    if (err is not null) return err;
    if (status is not null && status is not ("Open" or "PartiallyReceived" or "Closed"))
        return Results.Problem(title: "Bad request", detail: "status must be Open, PartiallyReceived or Closed.", statusCode: 400);
    return Results.Ok(await repo.ListPurchaseOrdersAsync(vendor, status, page, size));
});
api.MapGet("/purchase-orders/{poNumber}", async (string poNumber) =>
    await repo.GetPurchaseOrderAsync(poNumber) is { } po ? Results.Ok(po) : Results.Problem(title: "Purchase order not found", statusCode: 404));
api.MapGet("/purchase-orders/{poNumber}/receipts", async (string poNumber) =>
    await repo.GetPurchaseOrderAsync(poNumber) is null
        ? Results.Problem(title: "Purchase order not found", statusCode: 404)
        : Results.Ok(await repo.GetReceiptsAsync(poNumber, null)));
api.MapGet("/receipts/{receiptNo}", async (string receiptNo) =>
    (await repo.GetReceiptsAsync(null, receiptNo)).FirstOrDefault() is { } rc ? Results.Ok(rc) : Results.Problem(title: "Receipt not found", statusCode: 404));
api.MapGet("/invoices/lookup", async (string? vendor, string? number) =>
{
    if (string.IsNullOrWhiteSpace(vendor) || string.IsNullOrWhiteSpace(number))
        return Results.Problem(title: "Bad request", detail: "vendor and number are required.", statusCode: 400);
    return await repo.LookupInvoiceAsync(vendor, number) is { } inv ? Results.Ok(inv) : Results.Problem(title: "Invoice not found", statusCode: 404);
});

api.MapGet("/payments", async (HttpRequest r, string? vendor) =>
{
    var (page, size, err) = Paging(r);
    return err ?? Results.Ok(await repo.ListPaymentsAsync(vendor, page, size));
});
api.MapGet("/payments/{idempotencyKey}", async (string idempotencyKey) =>
{
    if (idempotencyKey.Length > 100) return Results.Problem(title: "Bad request", detail: "idempotencyKey must be at most 100 characters.", statusCode: 400);
    return await repo.GetPaymentAsync(idempotencyKey) is { } pay ? Results.Ok(pay) : Results.Problem(title: "Payment not found", statusCode: 404);
});

app.MapGet("/openapi.json", (HttpRequest r) => Results.Json(OpenApiDocument.Build(configuredUrl)));

app.Run();

namespace AgentPlatform.DemoLab.ErpApi
{
    /// <summary>Marker type so tests and user secrets can address this assembly.</summary>
    public sealed class ErpApiAssemblyMarker { }
}
