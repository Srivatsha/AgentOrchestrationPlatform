// File: BrowserTestSite.cs
// The local test website of the Browser engine tests (threat model "Test website"): a Kestrel host on 127.0.0.1:7801 that serves every page the live tests need, so no test
// touches the public internet. Pages: a form (text, textarea, checkbox, select, radio, submit), a client-paginated table, a server-paginated big table (cap test), a table of 1,200
// rows, dialogs (alert, confirm, prompt), same-origin and cross-origin iframes (the second origin is the host name frame.test, mapped by the TEST resolver to this same
// listener), slow elements, redirects (including a chain that ends on a blocked host), a blocked subresource, popups, a service-worker registration page, state pages (cookie,
// local storage, IndexedDB, cache) and a probe page that tries every outbound channel against a canary. The site records the Host header of every request (RequestedHosts) so a
// test can prove a blocked host's request never reached it, and counts named hits (clicks). Everything is deterministic; nothing here is random except the cached value.

using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.BrowserEngine.Tests.Site;

/// <summary>The local website the live tests browse.</summary>
public sealed partial class BrowserTestSite : IAsyncDisposable
{
    /// <summary>The port of the site (78xx range, owned by the browser chunk).</summary>
    public const int Port = 7801;

    /// <summary>The port of the HTTPS listener whose certificate is self-signed and so can never be trusted (BE-C14).</summary>
    public const int UntrustedTlsPort = 7803;

    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, int> _hits = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _hosts = new();
    private string _lastSubmission = "{}";

    /// <summary>Creates the site over its started web application.</summary>
    private BrowserTestSite(WebApplication app) => _app = app;

    /// <summary>Every Host header the site has seen (lower case, with port).</summary>
    public IReadOnlyCollection<string> RequestedHosts => _hosts.ToArray();

    /// <summary>Tells how often a named hit was recorded (for example "clicked").</summary>
    /// <param name="name">The name.</param>
    /// <returns>The count.</returns>
    public int Hits(string name) => _hits.TryGetValue(name, out var count) ? count : 0;

    /// <summary>Starts the site on the loopback address.</summary>
    /// <returns>The running site.</returns>
    public static async Task<BrowserTestSite> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=allowed.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("allowed.test");
        request.CertificateExtensions.Add(names.Build());
        using var selfSigned = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var certificate = new X509Certificate2(selfSigned.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.Exportable);
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, Port);
            options.Listen(IPAddress.Loopback, UntrustedTlsPort, listen => listen.UseHttps(certificate));
        });
        var app = builder.Build();
        var site = new BrowserTestSite(app);
        site.Map(app);
        await app.StartAsync().ConfigureAwait(false);
        return site;
    }

    /// <summary>Stops the site.</summary>
    /// <returns>A task that completes when the site has stopped.</returns>
    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Wraps a body in a minimal HTML page with a title.</summary>
    private static IResult Html(string body, string title = "page") =>
        Results.Content($"<!doctype html><html><head><meta charset=\"utf-8\"><title>{title}</title></head><body>{body}</body></html>", "text/html", Encoding.UTF8);

    /// <summary>Maps every page and endpoint of the test site.</summary>
    private void Map(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            _hosts.Enqueue(context.Request.Host.ToString().ToLowerInvariant());
            await next().ConfigureAwait(false);
        });

        app.MapGet("/", () => Html("<h1 id=\"h\">Test site</h1><a id=\"form-link\" href=\"/form\">form</a>", "Home"));
        app.MapGet("/blank", () => Html("<p id=\"p\">blank</p>", "Blank"));
        app.MapGet("/api/ping", (HttpContext c) => { Hit("ping"); return Results.Text("pong"); });
        app.MapPost("/api/clicked", () => { Hit("clicked"); return Results.Text("ok"); });
        app.MapGet("/api/hits", (string name) => Results.Text(Hits(name).ToString()));
        app.MapPost("/api/submit", async (HttpContext c) =>
        {
            using var reader = new StreamReader(c.Request.Body);
            _lastSubmission = await reader.ReadToEndAsync().ConfigureAwait(false);
            Hit("submit");
            return Results.Text("ok");
        });
        app.MapGet("/api/submitted", () => Results.Text(_lastSubmission, "application/json"));
        app.MapGet("/pixel.png", () => Results.Bytes(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="), "image/png"));

        app.MapGet("/form", () => Html(@"
<form id=""f"" onsubmit=""return false"">
  <label for=""name"">Name</label> <input id=""name"" name=""name"" type=""text"">
  <textarea id=""notes"" name=""notes""></textarea>
  <input id=""agree"" type=""checkbox""> <label for=""agree"">Agree</label>
  <select id=""color""><option value=""r"">Red</option><option value=""g"">Green</option><option value=""b"">Blue</option></select>
  <input type=""radio"" name=""size"" id=""small"" value=""s""><input type=""radio"" name=""size"" id=""large"" value=""l"">
  <button id=""send"" type=""button"" data-testid=""send-button"">Send</button>
  <button id=""count"" type=""button"">Count</button>
  <span id=""result""></span>
</form>
<script>
document.getElementById('send').addEventListener('click', async () => {
  const body = JSON.stringify({ name: document.getElementById('name').value, notes: document.getElementById('notes').value, agree: document.getElementById('agree').checked, color: document.getElementById('color').value });
  await fetch('/api/submit', { method: 'POST', body });
  document.getElementById('result').textContent = 'sent';
});
document.getElementById('count').addEventListener('click', () => { fetch('/api/clicked', { method: 'POST' }); });
document.addEventListener('keydown', e => { if (e.ctrlKey && e.key === 's') { document.getElementById('result').textContent = 'hotkey'; e.preventDefault(); } });
</script>", "Form"));

        // ---- secure text pages (BE-C19..BE-C24, BE-C31, BE-C33): every input event beacons the page's host, so a test can prove where a value landed (or that nothing was typed) ----
        const string InputBeacon = "<script>document.addEventListener('input', () => navigator.sendBeacon('/api/input?h=' + encodeURIComponent(location.hostname)), true);</script>";
        app.MapPost("/api/input", (string h) => { Hit("input-" + h); return Results.Text("ok"); });
        app.MapGet("/login", () => Html(@"
<form id=""lf"" onsubmit=""return false"">
  <input id=""user"" name=""user"" type=""text"" autocomplete=""off"">
  <input id=""pw"" name=""pw"" type=""password"" autocomplete=""off"">
  <input id=""search"" name=""search"" type=""text"">
  <input id=""off"" type=""text"" disabled>
  <input id=""hid"" type=""hidden"">
  <textarea id=""ta""></textarea>
  <div id=""ce"" contenteditable=""true"" style=""min-height:20px;border:1px solid #888""></div>
  <button id=""go"" type=""button"">Go</button>
</form>
<table id=""creds""><tr><th>who</th><th>secret</th></tr><tr><td>row</td><td><input id=""cellpw"" type=""password""></td></tr></table>" + InputBeacon, "Login"));
        app.MapGet("/login-redirect", () => Results.Redirect("http://other.test:7801/login"));
        app.MapGet("/login-inner", () => Html("<input id=\"pw\" name=\"pw\" type=\"password\"><input id=\"user\" type=\"text\">" + InputBeacon, "Inner"));
        app.MapGet("/login-frame", () => Html("<iframe id=\"x\" src=\"http://frame.test:7801/login-inner\" width=\"300\" height=\"80\"></iframe><input id=\"top-pw\" type=\"password\">" + InputBeacon, "LoginFrame"));
        app.MapGet("/login-blur", () => Html("<input id=\"pw\" name=\"pw\" type=\"password\" oninput=\"this.blur()\">" + InputBeacon, "LoginBlur")); // moves focus away as soon as it receives input
        app.MapGet("/login-mask", () => Html("<input id=\"pw\" name=\"pw\" type=\"password\" oninput=\"this.value = this.value.slice(0, 2)\">" + InputBeacon, "LoginMask")); // rewrites the value it received
        app.MapGet("/login-inner-spoof", () => Html("<input id=\"pw\" name=\"pw\" type=\"password\"><span id=\"o\"></span><script>self.origin = 'http://allowed.test:7801'; document.getElementById('o').textContent = self.origin;</script>" + InputBeacon, "InnerSpoof"));
        app.MapGet("/login-frame-spoof", () => Html("<iframe id=\"x\" src=\"http://frame.test:7801/login-inner-spoof\" width=\"300\" height=\"80\"></iframe>" + InputBeacon, "LoginFrameSpoof"));
        const string SpoofBody = "<input id=\"pw\" name=\"pw\" type=\"password\"><span id=\"o\"></span><script>self.origin = 'http://allowed.test:7801'; document.getElementById('o').textContent = self.origin;</script>" + InputBeacon;
        // F1 (opaque origin): documents at an ALLOWED url that are sandboxed (attribute or CSP) have an opaque origin but keep their URL, and their script overwrites the main-world self.origin.
        app.MapGet("/login-sandbox-spoof", () => Html("<iframe id=\"x\" sandbox=\"allow-scripts\" src=\"/login-inner-spoof\" width=\"300\" height=\"80\"></iframe>" + InputBeacon, "LoginSandboxSpoof"));
        app.MapGet("/login-inner-csp", (HttpContext context) => { context.Response.Headers["Content-Security-Policy"] = "sandbox allow-scripts"; return Html(SpoofBody, "InnerCsp"); });
        app.MapGet("/login-csp-frame", () => Html("<iframe id=\"x\" src=\"/login-inner-csp\" width=\"300\" height=\"80\"></iframe>" + InputBeacon, "LoginCspFrame"));
        app.MapGet("/login-top-csp", (HttpContext context) => { context.Response.Headers["Content-Security-Policy"] = "sandbox allow-scripts"; return Html(SpoofBody, "LoginTopCsp"); });
        app.MapGet("/login-same-frame", () => Html("<iframe id=\"x\" src=\"/login-inner\" width=\"300\" height=\"80\"></iframe>" + InputBeacon, "LoginSameFrame"));
        app.MapGet("/login-sandbox", () => Html("<iframe id=\"x\" sandbox=\"allow-scripts\" src=\"/login-inner\" width=\"300\" height=\"80\"></iframe>" + InputBeacon, "LoginSandbox"));
        app.MapGet("/login-srcdoc", () => Html("<iframe id=\"x\" srcdoc=\"&lt;input id=pw type=password&gt;\" width=\"300\" height=\"80\"></iframe>" + InputBeacon, "LoginSrcdoc"));
        app.MapGet("/login-slow-nav", () => Html("<input id=\"pw\" type=\"password\"><script>setTimeout(() => { location.href = 'http://other.test:7801/login'; }, 50);</script>" + InputBeacon, "LoginNav"));

        // ---- uploads and downloads (BE-C36, BE-C43) ----
        app.MapGet("/upload", () => Html("<input id=\"file\" type=\"file\" multiple><button id=\"pick\" type=\"button\" onclick=\"document.getElementById('file').click()\">Pick</button><span id=\"names\"></span><script>document.getElementById('file').addEventListener('change', e => { document.getElementById('names').textContent = Array.from(e.target.files).map(f => f.name + ':' + f.size).join(','); });</script>", "Upload"));
        app.MapGet("/download-small", () => Results.File(Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>"), "text/html", "evil name?.html"));
        app.MapGet("/download-big", () => Results.File(new byte[17 * 1024 * 1024], "application/octet-stream", "big.bin"));
        app.MapGet("/downloads", () => Html("<a id=\"small\" href=\"/download-small\" download>small</a><a id=\"big\" href=\"/download-big\" download>big</a><a id=\"blocked\" href=\"http://blocked.test:7801/download-small\" download>blocked</a>", "Downloads"));
        app.MapGet("/memory-bomb", () => Html("<button id=\"bomb\" onclick=\"const a=[]; for(;;){ a.push(new Array(1000000).fill(Math.random())); }\">bomb</button>", "Bomb"));

        app.MapGet("/big-page", () => Html("<pre>" + new string('x', 3 * 1024 * 1024) + "</pre>", "Big"));

        app.MapGet("/table", () => Html(TableWithClientPaging(), "Table"));
        app.MapGet("/bigtable", () => Html(BigTable(1200), "Big"));
        app.MapGet("/pagedtable", (int? page) => Html(PagedTable(page ?? 1), "Paged"));
        MapGridPages(app); // grid fixtures for extract_table (BrowserTestSite.Grids.cs)

        app.MapGet("/dialogs", () => Html(@"
<button id=""alert"" onclick=""alert('hello')"">alert</button>
<button id=""confirm"" onclick=""document.getElementById('r').textContent = 'confirm:' + confirm('sure?')"">confirm</button>
<button id=""prompt"" onclick=""document.getElementById('r').textContent = 'prompt:' + prompt('name?', 'x')"">prompt</button>
<span id=""r""></span>", "Dialogs"));

        app.MapGet("/frames", () => Html(@"
<iframe id=""same"" src=""/frame-inner"" width=""300"" height=""100""></iframe>
<iframe id=""cross"" src=""http://frame.test:7801/frame-inner"" width=""300"" height=""100""></iframe>", "Frames"));
        app.MapGet("/frame-inner", () => Html("<button id=\"inner-btn\">Inner</button><span id=\"inner-text\">inner content</span>", "Inner"));

        app.MapGet("/slow", () => Html("<p id=\"early\">early</p><script>setTimeout(() => { const s = document.createElement('span'); s.id = 'late'; s.textContent = 'late'; document.body.append(s); }, 1500);</script>", "Slow"));
        app.MapGet("/vanish", () => Html("<span id=\"temp\">temp</span><script>setTimeout(() => document.getElementById('temp').remove(), 1000);</script>", "Vanish"));

        app.MapGet("/redirect", (string to) => Results.Redirect(to));
        app.MapGet("/redirect-blocked", () => Results.Redirect("http://blocked.test:7801/secret"));
        app.MapGet("/chain-blocked", () => Results.Redirect("/chain-2"));
        app.MapGet("/chain-2", () => Results.Redirect("/chain-3"));
        app.MapGet("/chain-3", () => Results.Redirect("http://blocked.test:7801/secret"));
        app.MapGet("/redirect-other", () => Results.Redirect("http://other.test:7801/blank"));
        app.MapGet("/secret", () => { Hit("secret"); return Html("<p id=\"secret\">SECRET</p>"); });

        app.MapGet("/subresource", () => Html(@"
<img id=""ok"" src=""http://allowed.test:7801/pixel.png"" onload=""document.getElementById('s').textContent += 'ok;'"">
<img id=""bad"" src=""http://blocked.test:7801/pixel.png"" onerror=""document.getElementById('s').textContent += 'bad-failed;'"">
<span id=""s""></span>", "Sub"));
        app.MapGet("/blocked-iframe", () => Html("<iframe id=\"x\" src=\"http://blocked.test:7801/secret\"></iframe><span id=\"s\">framed</span>", "BlockedFrame"));
        app.MapGet("/popup", () => Html(@"
<button id=""open-bad"" onclick=""window.open('http://blocked.test:7801/secret')"">bad</button>
<button id=""open-ok"" onclick=""window.open('/blank')"">ok</button>
<button id=""open-many"" onclick=""for (let i = 0; i < 25; i++) window.open('/blank?i=' + i)"">many</button>", "Popup"));

        app.MapGet("/links", () => Html(@"
<a id=""to-file"" href=""file:///C:/Windows/win.ini"">file</a>
<a id=""to-data"" href=""data:text/html,<p>data</p>"">data</a>
<a id=""to-blank"" href=""/blank"">blank</a>", "Links"));

        app.MapGet("/sw", () => Html(@"<span id=""sw"">pending</span>
<script>
(async () => {
  const el = document.getElementById('sw');
  if (!('serviceWorker' in navigator)) { el.textContent = 'absent'; return; }
  try { await navigator.serviceWorker.register('/sw.js'); el.textContent = 'registered'; } catch (e) { el.textContent = 'rejected'; }
})();
</script>", "SW"));
        app.MapGet("/sw.js", () => Results.Content("self.addEventListener('fetch', () => {});", "text/javascript"));

        app.MapGet("/state-set", () => Html(@"<span id=""done"">pending</span>
<script>
document.cookie = 'bestate=1; path=/';
localStorage.setItem('bestate', '1');
const open = indexedDB.open('bestate', 1);
open.onupgradeneeded = () => open.result.createObjectStore('s');
open.onsuccess = () => { const tx = open.result.transaction('s', 'readwrite'); tx.objectStore('s').put('1', 'k'); tx.oncomplete = () => { document.getElementById('done').textContent = 'set'; }; };
</script>", "StateSet"));
        app.MapGet("/state-get", () => Html(@"<span id=""state"">pending</span>
<script>
(async () => {
  const cookie = document.cookie.includes('bestate=1');
  const local = localStorage.getItem('bestate') === '1';
  const dbs = indexedDB.databases ? (await indexedDB.databases()).some(d => d.name === 'bestate') : false;
  document.getElementById('state').textContent = JSON.stringify({ cookie, local, idb: dbs });
})();
</script>", "StateGet"));
        app.MapGet("/cached", (HttpContext c) =>
        {
            c.Response.Headers.CacheControl = "public, max-age=3600";
            return Html($"<span id=\"v\">{Guid.NewGuid():N}</span>", "Cached");
        });

        app.MapGet("/marker", (string m) => Html(
            "<span id=\"s\">marker page</span><script>const m = " + JsonSerializer.Serialize(m) + ";" +
            "console.log(m); console.error(m); setTimeout(() => { throw new Error(m); }, 0); fetch('http://blocked.test:7801/?q=' + encodeURIComponent(m)).catch(() => { });" +
            "document.title = m;</script>", "Marker"));
        app.MapGet("/rtc", () => Html(@"<span id=""r"">pending</span>
<script>
(async () => {
  const result = { rtc: typeof RTCPeerConnection, webkit: typeof webkitRTCPeerConnection, wt: typeof WebTransport };
  try { const pc = new RTCPeerConnection({ iceServers: [{ urls: ['stun:127.0.0.1:7815', 'turn:127.0.0.1:7815'] }] }); pc.createDataChannel('x'); await pc.setLocalDescription(await pc.createOffer()); } catch (e) { }
  try { new WebTransport('https://127.0.0.1:7816/'); } catch (e) { }
  await new Promise(r => setTimeout(r, 1500));
  document.getElementById('r').textContent = JSON.stringify(result);
})();
</script>", "RTC"));
        app.MapGet("/probe", () => Html(ProbePage(), "Probe"));
        app.MapGet("/probe-markup", (string t) => Html(
            $"<link rel=\"dns-prefetch\" href=\"//blocked.test\"><link rel=\"preconnect\" href=\"http://blocked.test:7801\"><link rel=\"prefetch\" href=\"http://blocked.test:7801/secret\">" +
            $"<link rel=\"prerender\" href=\"http://blocked.test:7801/secret\"><link rel=\"preconnect\" href=\"{WebUtility.HtmlEncode(t)}\"><link rel=\"prefetch\" href=\"{WebUtility.HtmlEncode(t)}/x\">" +
            "<script type=\"speculationrules\">{\"prefetch\":[{\"source\":\"list\",\"urls\":[\"http://127.0.0.1:7817/\"]}]}</script><script>fetch('http://allowed.test:7801/api/ping').catch(() => 0); fetch('http://blocked.test:7801/secret').catch(() => 0);</script><span id=\"s\">markup</span>", "Markup"));
    }

    /// <summary>Counts one hit of a named counter and remembers when it happened.</summary>
    private void Hit(string name)
    {
        _firstHit.TryAdd(name, DateTime.UtcNow);
        _hitLog.Enqueue((name, DateTime.UtcNow));
        _hits.AddOrUpdate(name, 1, (_, count) => count + 1);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _firstHit = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentQueue<(string Name, DateTime Utc)> _hitLog = new();

    /// <summary>The time of the first hit of a named counter at or after a moment, or null when there is none.</summary>
    /// <param name="name">The counter.</param>
    /// <param name="sinceUtc">The moment.</param>
    /// <returns>The UTC time.</returns>
    public DateTime? FirstHitAfter(string name, DateTime sinceUtc) => _hitLog.Where(h => h.Name == name && h.Utc >= sinceUtc).Select(h => (DateTime?)h.Utc).OrderBy(t => t).FirstOrDefault();

    /// <summary>The time of the first hit of a named counter, or null when it has none.</summary>
    /// <param name="name">The counter.</param>
    /// <returns>The UTC time.</returns>
    public DateTime? FirstHitUtc(string name) => _firstHit.TryGetValue(name, out var at) ? at : null;

    /// <summary>Builds a run of numbered table rows.</summary>
    private static string Rows(int from, int count) =>
        string.Join(string.Empty, Enumerable.Range(from, count).Select(i => $"<tr><td>{i}</td><td>name{i}</td><td>{i * 2}</td></tr>"));

    /// <summary>Builds a page whose table is paged in the browser by a next button.</summary>
    private static string TableWithClientPaging() => @"
<table id=""t""><thead><tr><th>Id</th><th>Name</th><th>Value</th></tr></thead><tbody id=""b""></tbody></table>
<button id=""prev"">Prev</button> <button id=""next"">Next</button> <span id=""pg"">1</span>
<script>
const total = 35, size = 10; let page = 1;
function draw() {
  const body = document.getElementById('b'); body.innerHTML = '';
  for (let i = (page - 1) * size + 1; i <= Math.min(total, page * size); i++) { const r = body.insertRow(); r.insertCell().textContent = i; r.insertCell().textContent = 'name' + i; r.insertCell().textContent = i * 2; }
  document.getElementById('pg').textContent = page;
  document.getElementById('next').disabled = page * size >= total;
}
document.getElementById('next').addEventListener('click', () => { page++; draw(); });
document.getElementById('prev').addEventListener('click', () => { if (page > 1) { page--; draw(); } });
draw();
</script>";

    /// <summary>Builds a page with a table of the given number of rows.</summary>
    private static string BigTable(int rows) =>
        "<table id=\"t\"><thead><tr><th>Id</th><th>Name</th><th>Value</th></tr></thead><tbody>" + Rows(1, rows) + "</tbody></table>";

    /// <summary>Builds one server page of the paged table.</summary>
    private static string PagedTable(int page) =>
        "<table id=\"t\"><thead><tr><th>Id</th><th>Name</th><th>Value</th></tr></thead><tbody>" + Rows((page - 1) * 400 + 1, 400) + "</tbody></table>"
        + (page < 3 ? $"<a id=\"next\" href=\"/pagedtable?page={page + 1}\">Next</a>" : "<span id=\"end\">end</span>");

    /// <summary>Builds the probe page that tries to reach loopback targets by every channel a page has.</summary>
    private static string ProbePage() => @"
<button id=""go"">go</button> <span id=""status"">idle</span>
<script>
const t = new URLSearchParams(location.search).get('t') || 'http://127.0.0.1:7810';
const wsTarget = t.replace('http://', 'ws://');
document.getElementById('go').addEventListener('click', async () => {
  const tries = [];
  tries.push(fetch(t + '/fetch', { mode: 'no-cors' }).catch(() => 0));
  const img = new Image(); img.src = t + '/img';
  const s = document.createElement('script'); s.src = t + '/script.js'; document.head.append(s);
  const f = document.createElement('iframe'); f.src = t + '/iframe'; document.body.append(f);
  const form = document.createElement('form'); form.method = 'POST'; form.action = t + '/form'; const fr = document.createElement('iframe'); fr.name = 'sink'; form.target = 'sink'; document.body.append(fr, form); form.submit();
  try { navigator.sendBeacon(t + '/beacon', 'x'); } catch (e) { }
  try { const ws = new WebSocket(wsTarget + '/ws'); ws.onerror = () => { }; } catch (e) { }
  try { window.open(t + '/popup'); } catch (e) { }
  const chain = new Image(); chain.src = '/redirect?to=' + encodeURIComponent(t + '/chain');
  tries.push(fetch('http://allowed.test:7801/api/ping').catch(() => 0));
  await Promise.all(tries);
  document.getElementById('status').textContent = 'probed';
});
</script>";
}
