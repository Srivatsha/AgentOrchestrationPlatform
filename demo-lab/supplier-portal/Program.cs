// File: Program.cs. Fake supplier portal for the AP demo lab: plain server-rendered HTML (no JavaScript), login with CSRF
// token, session cookie (HttpOnly, SameSite=Strict), paged and filterable invoice list, PDF download.
// Config (environment variables or user secrets): DEMOLAB_PORTAL_PASSWORD (required), DEMOLAB_PORTAL_INVOICE_DIR (required),
// DEMOLAB_PORTAL_URL (default http://127.0.0.1:6620), DEMOLAB_PORTAL_ACCOUNTS (optional "user=V1001,user2=V1002";
// default supplier1..supplier4 mapped to V1001..V1004, plus the buyer-side account ap-clerk, which sees every vendor's
// invoices the way an AP team does on a supplier network). Development only.
using System.Net;
using System.Security.Cryptography;
using AgentPlatform.DemoLab.Shared;
using AgentPlatform.DemoLab.SupplierPortal;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddUserSecrets<PortalAssemblyMarker>(optional: true);
var portalUrl = builder.Configuration["DEMOLAB_PORTAL_URL"] ?? "http://127.0.0.1:6620";
if (builder.Configuration["urls"] is null && builder.Configuration["ASPNETCORE_URLS"] is null) builder.WebHost.UseUrls(portalUrl);

var app = builder.Build();
HostGuard.EnsureAllowedEnvironment(app.Environment.EnvironmentName, app.Configuration["DEMOLAB_ALLOW_NON_DEV"]);
var password = app.Configuration["DEMOLAB_PORTAL_PASSWORD"];
var invoiceDir = app.Configuration["DEMOLAB_PORTAL_INVOICE_DIR"];
if (string.IsNullOrWhiteSpace(password)) throw new InvalidOperationException("DEMOLAB_PORTAL_PASSWORD is required (environment variable or user secrets).");
if (string.IsNullOrWhiteSpace(invoiceDir)) throw new InvalidOperationException("DEMOLAB_PORTAL_INVOICE_DIR is required.");

var accounts = (app.Configuration["DEMOLAB_PORTAL_ACCOUNTS"] ?? "supplier1=V1001,supplier2=V1002,supplier3=V1003,supplier4=V1004,ap-clerk=*")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Select(s => s.Split('=', 2)).Where(p => p.Length == 2 && InvoiceCatalog.IsAccountVendor(p[1]))
    .Select(p => new PortalAccount(p[0], p[1])).ToList();
var catalog = new InvoiceCatalog(invoiceDir);
var sessions = new SessionStore();
var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SupplierPortal");
const string SessionCookie = "dl_session";
const string CsrfCookie = "dl_csrf";
const int PageSize = 10;

// Unhandled errors become a plain 500 page without detail or stack trace (Development would otherwise show the
// developer exception page, for example on a POST /login with a non-form body).
app.UseExceptionHandler(errorApp => errorApp.Run(async ctx =>
{
    ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await Html.Page("Supplier Portal - Error", "<h1>Something went wrong</h1><p>Please try again.</p>", 500).ExecuteAsync(ctx);
}));

// Hardening headers on every response.
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Cache-Control"] = "no-store";
    ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'";
    await next();
});

app.MapGet("/", (HttpContext ctx) => Results.Redirect(sessions.Get(ctx.Request.Cookies[SessionCookie]) is null ? "/login" : "/invoices"));

app.MapGet("/login", (HttpContext ctx) =>
{
    var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    ctx.Response.Cookies.Append(CsrfCookie, token, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true });
    return Html.Page("Supplier Portal - Sign in", Html.LoginForm(token, null));
});

app.MapPost("/login", async (HttpContext ctx) =>
{
    var form = await ctx.Request.ReadFormAsync();
    var cookieToken = ctx.Request.Cookies[CsrfCookie];
    if (string.IsNullOrEmpty(cookieToken) || !HostGuard.FixedTimeEquals(cookieToken, form["csrf"].ToString()))
    {
        log.LogWarning("Portal login rejected: CSRF token mismatch from {Remote}", ctx.Connection.RemoteIpAddress);
        return Html.Page("Supplier Portal - Sign in", Html.LoginForm(cookieToken ?? "", "Your session expired. Please try again."), 403);
    }
    var user = form["username"].ToString();
    var account = accounts.FirstOrDefault(a => HostGuard.FixedTimeEquals(a.Username, user));
    var passwordOk = HostGuard.FixedTimeEquals(form["password"].ToString(), password);
    if (account is null || !passwordOk)
    {
        log.LogWarning("Portal login failed for a user name of length {Length} from {Remote}", user.Length, ctx.Connection.RemoteIpAddress);
        await Task.Delay(250);
        return Html.Page("Supplier Portal - Sign in", Html.LoginForm(cookieToken, "Invalid username or password."));
    }
    var id = sessions.Create(account, out _);
    ctx.Response.Cookies.Append(SessionCookie, id, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true });
    ctx.Response.Cookies.Delete(CsrfCookie);
    log.LogInformation("Portal login for {Vendor}", account.VendorCode);
    return Results.Redirect("/invoices");
});

app.MapPost("/logout", async (HttpContext ctx) =>
{
    var id = ctx.Request.Cookies[SessionCookie];
    var session = sessions.Get(id);
    var form = await ctx.Request.ReadFormAsync();
    if (session is not null && HostGuard.FixedTimeEquals(session.CsrfToken, form["csrf"].ToString()))
    {
        sessions.Remove(id);
        ctx.Response.Cookies.Delete(SessionCookie);
    }
    return Results.Redirect("/login");
});

app.MapGet("/invoices", (HttpContext ctx) =>
{
    var session = sessions.Get(ctx.Request.Cookies[SessionCookie]);
    if (session is null) return Results.Redirect("/login");
    var status = ctx.Request.Query["status"].ToString();
    DateOnly? from = DateOnly.TryParse(ctx.Request.Query["from"], out var f) ? f : null;
    DateOnly? to = DateOnly.TryParse(ctx.Request.Query["to"], out var t) ? t : null;
    var all = catalog.List(session.VendorCode)
        .Where(i => status.Length == 0 || i.Status == status)
        .Where(i => from is null || i.Date >= from).Where(i => to is null || i.Date <= to).ToList();
    var pages = Math.Max(1, (all.Count + PageSize - 1) / PageSize);
    var page = Math.Clamp(int.TryParse(ctx.Request.Query["page"], out var p) ? p : 1, 1, pages);
    return Html.Page("Supplier Portal - Invoices", Html.InvoiceList(session, all.Skip((page - 1) * PageSize).Take(PageSize).ToList(), page, pages, all.Count, status,
        ctx.Request.Query["from"].ToString(), ctx.Request.Query["to"].ToString()));
});

app.MapGet("/download", (HttpContext ctx) =>
{
    var session = sessions.Get(ctx.Request.Cookies[SessionCookie]);
    if (session is null) return Results.Redirect("/login");
    var path = catalog.Resolve(session.VendorCode, ctx.Request.Query["file"]);
    if (path is null) return Results.NotFound();
    return Results.File(path, "application/pdf", Path.GetFileName(path));
});

app.Run();

namespace AgentPlatform.DemoLab.SupplierPortal
{
    /// <summary>Marker type so tests and user secrets can address this assembly.</summary>
    public sealed class PortalAssemblyMarker { }

    /// <summary>Tiny HTML renderer; every dynamic value is HTML-encoded.</summary>
    internal static class Html
    {
        private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

        /// <summary>Wraps a body in the page shell and returns an HTML result with the given status code.</summary>
        public static IResult Page(string title, string body, int status = 200) => Results.Content(
            "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>" + E(title) + "</title>" +
            "<style>body{font-family:Arial,sans-serif;margin:2rem;max-width:60rem}table{border-collapse:collapse;width:100%}" +
            "td,th{border:1px solid #bbb;padding:.35rem .6rem;text-align:left}th{background:#eee}.err{color:#a00}</style></head><body>" +
            body + "</body></html>", "text/html; charset=utf-8", System.Text.Encoding.UTF8, status);

        /// <summary>Renders the login form with its CSRF token and optional error.</summary>
        public static string LoginForm(string csrf, string? error) =>
            "<h1>Supplier Portal</h1><p>Demo lab only. Fake data.</p>" +
            (error is null ? "" : "<p id=\"login-error\" class=\"err\" role=\"alert\">" + E(error) + "</p>") +
            "<form method=\"post\" action=\"/login\" autocomplete=\"off\"><input type=\"hidden\" name=\"csrf\" value=\"" + E(csrf) + "\">" +
            "<p><label>Username <input id=\"username\" name=\"username\" type=\"text\"></label></p>" +
            "<p><label>Password <input id=\"password\" name=\"password\" type=\"password\"></label></p>" +
            "<p><button id=\"login-button\" type=\"submit\">Sign in</button></p></form>";

        /// <summary>
        /// Renders the invoice list page.
        /// Steps: header with logout form; filter form (status and dates); table of the current page; paging links
        /// carrying the filters.
        /// </summary>
        public static string InvoiceList(PortalSession s, List<PortalInvoice> rows, int page, int pages, int total, string status, string from, string to)
        {
            var sb = new System.Text.StringBuilder();
            var allVendors = s.VendorCode == InvoiceCatalog.AllVendors;
            sb.Append("<h1>Invoices</h1><p>Signed in as ").Append(E(s.Username)).Append(" (").Append(allVendors ? "all vendors" : E(s.VendorCode)).Append(")</p>");
            sb.Append("<form method=\"post\" action=\"/logout\"><input type=\"hidden\" name=\"csrf\" value=\"").Append(E(s.CsrfToken))
              .Append("\"><button id=\"logout-button\" type=\"submit\">Sign out</button></form>");
            sb.Append("<form method=\"get\" action=\"/invoices\"><label>Status <select id=\"filter-status\" name=\"status\">");
            foreach (var o in new[] { "", "Submitted", "Approved", "Paid" })
                sb.Append("<option value=\"").Append(E(o)).Append(o == status ? "\" selected>" : "\">").Append(o.Length == 0 ? "All" : o).Append("</option>");
            sb.Append("</select></label> <label>From <input id=\"filter-from\" name=\"from\" type=\"date\" value=\"").Append(E(from))
              .Append("\"></label> <label>To <input id=\"filter-to\" name=\"to\" type=\"date\" value=\"").Append(E(to))
              .Append("\"></label> <button id=\"filter-apply\" type=\"submit\">Apply</button></form>");
            sb.Append("<table id=\"invoice-table\"><thead><tr>").Append(allVendors ? "<th>Vendor</th>" : "").Append("<th>Invoice</th><th>Date</th><th>Total</th><th>Status</th><th>PDF</th></tr></thead><tbody>");
            foreach (var r in rows)
                sb.Append("<tr id=\"row-").Append(E(r.InvoiceNumber)).Append("\">").Append(allVendors ? "<td>" + E(r.File.Split('_')[0]) + "</td>" : "").Append("<td>").Append(E(r.InvoiceNumber)).Append("</td><td>")
                  .Append(r.Date.ToString("yyyy-MM-dd")).Append("</td><td>").Append(E(r.Total ?? "-")).Append("</td><td>").Append(E(r.Status))
                  .Append("</td><td><a class=\"download-link\" href=\"/download?file=").Append(Uri.EscapeDataString(r.File)).Append("\">Download</a></td></tr>");
            sb.Append("</tbody></table>");
            string Link(int p) => $"/invoices?status={Uri.EscapeDataString(status)}&from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}&page={p}";
            sb.Append("<p>").Append(page > 1 ? $"<a id=\"page-prev\" href=\"{E(Link(page - 1))}\">Previous</a>" : "<span id=\"page-prev\">Previous</span>");
            sb.Append(" <span id=\"page-info\">Page ").Append(page).Append(" of ").Append(pages).Append(" (").Append(total).Append(" invoices)</span> ");
            sb.Append(page < pages ? $"<a id=\"page-next\" href=\"{E(Link(page + 1))}\">Next</a>" : "<span id=\"page-next\">Next</span>").Append("</p>");
            return sb.ToString();
        }
    }
}
