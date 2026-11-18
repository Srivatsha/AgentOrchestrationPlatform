// File: PortalTests.cs. Tests of the fake supplier portal through WebApplicationFactory with a temporary invoice folder:
// login success and failure, CSRF, list, pagination, filter, PDF download, path traversal, logout and drop-in files,
// no stack traces on errors; plus the seeder's database-name guard (kept here because it needs no SQL fixture).
using System.Net;
using System.Text.RegularExpressions;
using AgentPlatform.DemoLab.SupplierPortal;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AgentPlatform.DemoLab.Tests;

/// <summary>Supplier portal tests (no database needed).</summary>
public class PortalTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "demolab-portal-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly string _password = "pw-" + Guid.NewGuid().ToString("N");
    private readonly WebApplicationFactory<PortalAssemblyMarker> _factory;

    /// <summary>Creates 25 invoices for V1001, one for V1002 and a stray secret file, then the factory.</summary>
    public PortalTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "V1001"));
        Directory.CreateDirectory(Path.Combine(_root, "V1002"));
        for (var i = 1; i <= 25; i++) AddInvoice("V1001", $"INV-T-{i:0000}");
        AddInvoice("V1002", "INV-OTHER-0001");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(_root)!, "secret.pdf"), "%PDF-secret");
        _factory = new WebApplicationFactory<PortalAssemblyMarker>().WithWebHostBuilder(b =>
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DEMOLAB_PORTAL_PASSWORD"] = _password, ["DEMOLAB_PORTAL_INVOICE_DIR"] = _root,
            })));
    }

    /// <summary>Writes a generated-style PDF for a vendor into the portal folder (as the drop script would).</summary>
    private void AddInvoice(string vendor, string number) =>
        File.WriteAllBytes(Path.Combine(_root, vendor, $"{vendor}_{number}.pdf"),
            InvoiceFactory_Render(GeneratorTests.SampleDoc(number)));

    /// <summary>Renders a sample invoice PDF.</summary>
    private static byte[] InvoiceFactory_Render(AgentPlatform.DemoLab.InvoiceGenerator.InvoiceDoc doc) =>
        new AgentPlatform.DemoLab.InvoiceGenerator.ClassicTemplate().Render(doc);

    /// <summary>Removes the temp folder and factory.</summary>
    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_root, true);
        File.Delete(Path.Combine(Path.GetDirectoryName(_root)!, "secret.pdf"));
    }

    /// <summary>A client that keeps cookies but does not follow redirects.</summary>
    private HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    /// <summary>Posts the login form with a valid CSRF token taken from the login page.</summary>
    private static async Task<HttpResponseMessage> Login(HttpClient c, string user, string password, string? csrfOverride = null)
    {
        var page = await (await c.GetAsync("/login")).Content.ReadAsStringAsync();
        var token = Regex.Match(page, "name=\"csrf\" value=\"([0-9A-F]+)\"").Groups[1].Value;
        return await c.PostAsync("/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["csrf"] = csrfOverride ?? token, ["username"] = user, ["password"] = password,
        }));
    }

    /// <summary>The login page has the documented element ids and the CSRF cookie is HttpOnly and SameSite=Strict.</summary>
    [Fact]
    public async Task LoginPage_HasFormAndSafeCookie()
    {
        var r = await Client().GetAsync("/login");
        var html = await r.Content.ReadAsStringAsync();
        foreach (var id in new[] { "username", "password", "login-button" }) Assert.Contains($"id=\"{id}\"", html);
        var cookie = r.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith("dl_csrf="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Good credentials redirect to the list and set an HttpOnly SameSite=Strict session cookie.</summary>
    [Fact]
    public async Task Login_Succeeds()
    {
        var c = Client();
        var r = await Login(c, "supplier1", _password);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/invoices", r.Headers.Location!.OriginalString);
        var cookie = r.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith("dl_session="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/invoices")).StatusCode);
    }

    /// <summary>Wrong password and unknown user show #login-error and give no session.</summary>
    [Fact]
    public async Task Login_Fails_WithBadCredentials()
    {
        var c = Client();
        foreach (var (u, p) in new[] { ("supplier1", "wrong"), ("nobody", _password) })
        {
            var r = await Login(c, u, p);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Contains("id=\"login-error\"", await r.Content.ReadAsStringAsync());
        }
        Assert.Equal(HttpStatusCode.Redirect, (await c.GetAsync("/invoices")).StatusCode);
    }

    /// <summary>A missing or wrong CSRF token is rejected even with valid credentials.</summary>
    [Fact]
    public async Task Login_RequiresCsrfToken()
    {
        var c = Client();
        var r = await Login(c, "supplier1", _password, csrfOverride: "BAD");
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        var fresh = Client(); // no cookie at all
        var noCookie = await fresh.PostAsync("/login", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["csrf"] = "", ["username"] = "supplier1", ["password"] = _password }));
        Assert.Equal(HttpStatusCode.Forbidden, noCookie.StatusCode);
    }

    /// <summary>The list shows 10 rows per page with paging controls, filters and per-row download links.</summary>
    [Fact]
    public async Task List_PagesAndFilters()
    {
        var c = Client();
        await Login(c, "supplier1", _password);
        var p1 = await c.GetStringAsync("/invoices");
        Assert.Contains("id=\"invoice-table\"", p1);
        Assert.Equal(10, Regex.Matches(p1, "<tr id=\"row-INV-").Count);
        Assert.Equal(10, Regex.Matches(p1, "class=\"download-link\"").Count);
        Assert.Contains("Page 1 of 3", p1);
        Assert.Contains("id=\"filter-status\"", p1);
        Assert.Contains("id=\"filter-apply\"", p1);
        Assert.Contains("<a id=\"page-next\"", p1);
        Assert.Contains("<span id=\"page-prev\"", p1);
        var p3 = await c.GetStringAsync("/invoices?page=3");
        Assert.Equal(5, Regex.Matches(p3, "<tr id=\"row-INV-").Count);
        Assert.Contains("<a id=\"page-prev\"", p3);
        Assert.Contains("<span id=\"page-next\"", p3);
        Assert.DoesNotContain("INV-OTHER-0001", p1 + p3); // other vendor's invoice never listed

        var future = await c.GetStringAsync("/invoices?from=2999-01-01");
        Assert.Empty(Regex.Matches(future, "<tr id=\"row-"));
        var statusFiltered = await c.GetStringAsync("/invoices?status=Paid&pageSize=100");
        Assert.All(Regex.Matches(statusFiltered, "<td>(Submitted|Approved|Paid)</td>").Select(m => m.Groups[1].Value), s => Assert.Equal("Paid", s));
    }

    /// <summary>A PDF dropped into the folder appears in the list on the next request.</summary>
    [Fact]
    public async Task DroppedInvoice_ShowsUp()
    {
        var c = Client();
        await Login(c, "supplier1", _password);
        AddInvoice("V1001", "INV-DROP-0001");
        Assert.Contains("row-INV-DROP-0001", await c.GetStringAsync("/invoices?page=1&pageSize=100") + await c.GetStringAsync("/invoices?page=3") + await c.GetStringAsync("/invoices?page=2"));
    }

    /// <summary>Download returns the PDF; traversal, foreign-vendor and unauthenticated attempts are refused.</summary>
    [Fact]
    public async Task Download_ReturnsPdf_AndRejectsTraversal()
    {
        var c = Client();
        Assert.Equal(HttpStatusCode.Redirect, (await c.GetAsync("/download?file=V1001_INV-T-0001.pdf")).StatusCode);
        await Login(c, "supplier1", _password);
        var ok = await c.GetAsync("/download?file=V1001_INV-T-0001.pdf");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("application/pdf", ok.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString((await ok.Content.ReadAsByteArrayAsync())[..4]));

        foreach (var bad in new[] { "..%2Fsecret.pdf", "..%2F..%2Fsecret.pdf", "..%5C..%5Csecret.pdf", "V1002%2FV1002_INV-OTHER-0001.pdf",
                                    "V1002_INV-OTHER-0001.pdf", "%2Fetc%2Fpasswd", "C%3A%5CWindows%5Cwin.ini", "V1001_INV-T-0001.pdf%00.txt", "", "..", "V1001_..%2F..%2Fsecret.pdf" })
            Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/download?file=" + bad)).StatusCode);
    }

    /// <summary>
    /// The buyer-side ap-clerk account sees every vendor's invoices with a Vendor column and can download any of them,
    /// and traversal attempts are still refused.
    /// </summary>
    [Fact]
    public async Task ApClerk_SeesAllVendors_AndDownloads()
    {
        var c = Client();
        await Login(c, "ap-clerk", _password);
        var p1 = await c.GetStringAsync("/invoices");
        Assert.Contains("(all vendors)", p1);
        Assert.Contains("<th>Vendor</th>", p1);
        Assert.Contains("Page 1 of 3 (26 invoices)", p1);
        var all = p1 + await c.GetStringAsync("/invoices?page=2") + await c.GetStringAsync("/invoices?page=3");
        Assert.Contains("row-INV-OTHER-0001", all);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/download?file=V1002_INV-OTHER-0001.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/download?file=V1001_INV-T-0001.pdf")).StatusCode);
        foreach (var bad in new[] { "..%2Fsecret.pdf", "V9999_INV-NONE-0001.pdf", "V1001_..%2F..%2Fsecret.pdf", "" })
            Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/download?file=" + bad)).StatusCode);
    }

    /// <summary>Logout (with its token) ends the session.</summary>
    [Fact]
    public async Task Logout_EndsSession()
    {
        var c = Client();
        await Login(c, "supplier1", _password);
        var page = await c.GetStringAsync("/invoices");
        var token = Regex.Match(page, "action=\"/logout\"><input type=\"hidden\" name=\"csrf\" value=\"([0-9A-F]+)\"").Groups[1].Value;
        var bad = await c.PostAsync("/logout", new FormUrlEncodedContent(new Dictionary<string, string> { ["csrf"] = "nope" }));
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/invoices")).StatusCode); // bad token does not log out
        await c.PostAsync("/logout", new FormUrlEncodedContent(new Dictionary<string, string> { ["csrf"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, (await c.GetAsync("/invoices")).StatusCode);
    }

    /// <summary>An unhandled error (login posted as JSON, not a form) returns a plain 500 page with no stack trace.</summary>
    [Fact]
    public async Task UnhandledError_ShowsNoStackTrace()
    {
        var r = await Client().PostAsync("/login", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
        var body = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.InternalServerError, r.StatusCode);
        Assert.DoesNotContain("Exception", body);
        Assert.DoesNotContain(" at ", body);
    }

    /// <summary>The seeder refuses every database name except DemoLabErp and DemoLabErpTest_* (no SQL needed).</summary>
    [Theory]
    [InlineData("AgentPlatformDev")]
    [InlineData("AgentPlatformOwnerTest")]
    [InlineData("master")]
    [InlineData("")]
    [InlineData("DemoLabErpX")]
    public void Seeder_RefusesOtherDatabases(string name) =>
        Assert.Throws<InvalidOperationException>(() => AgentPlatform.DemoLab.ErpDb.ErpSeeder.EnsureLabDatabaseName(name));
}
