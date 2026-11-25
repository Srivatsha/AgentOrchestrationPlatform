// File: DefinitionEngineTests.cs
// [HTTP] tests of the real HTTP definition engine (build-connector-framework; controls C11, C31, C33, and the egress rules the engine shares with the
// legacy connector). The engine is the real HttpDefinitionEngine behind the real named client "AgentToolkit.HttpEngine", the real SSRF-safe connect
// callback and the real outbound policy (the fixed protections: no host list; loopback only when the environment is exactly Development); the upstream is a
// real listener on localhost (LoopbackServer), so the providers run as Development. The only test-only part is the address classifier hook that lets the
// policy accept 127.0.0.1 and ::1 (see INetworkAddressClassifier); the scheme and connect-time checks are the production ones. Each test builds its own provider, so breaker and rate-limit state never leaks between tests.

using System.Net;
using System.Text;
using System.Text.Json;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Infrastructure.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Definitions;

/// <summary>The host environment of a test provider (SE-D04: the Toolkit reads the environment from IHostEnvironment only, never a configuration key).</summary>
internal sealed class TestHostEnvironment : Microsoft.Extensions.Hosting.IHostEnvironment
{
    /// <summary>Creates the environment.</summary>
    /// <param name="name">The environment name.</param>
    public TestHostEnvironment(string name) => EnvironmentName = name;

    /// <inheritdoc/>
    public string EnvironmentName { get; set; }

    /// <inheritdoc/>
    public string ApplicationName { get; set; } = "AgentToolkit.Tests";

    /// <inheritdoc/>
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

    /// <inheritdoc/>
    public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
}

/// <summary>Lets the outbound policy accept loopback addresses (test only).</summary>
internal sealed class AllowLoopbackClassifier : INetworkAddressClassifier
{
    /// <inheritdoc/>
    public bool IsPrivateOrReserved(IPAddress address) => !IPAddress.IsLoopback(address);
}

/// <summary>Runs the allocation-measuring tests of this assembly one at a time and alone (Q5): they read process-wide allocation counters.</summary>
[CollectionDefinition("alloc", DisableParallelization = true)]
public sealed class AllocationCollection
{
}

/// <summary>The real engine against real loopback servers. Collection "alloc": one test here measures process-wide allocation, so nothing runs beside it.</summary>
[Collection("alloc")]
public sealed class DefinitionEngineTests
{
    /// <summary>Builds a provider over the real Toolkit registrations.</summary>
    /// <param name="environment">The host environment name; loopback (the test servers) is allowed only in exactly Development.</param>
    /// <param name="maxPages">The engine page limit.</param>
    /// <returns>The provider.</returns>
    private static ServiceProvider Provider(string environment = "Development", int maxPages = 10)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AgentToolkit:HttpEngineMaxPages"] = maxPages.ToString(),
            ["AgentToolkit:CircuitBreakerFailureThreshold"] = "3",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(new TestHostEnvironment(environment));
        services.AddAgentToolkit(configuration, "Server=.;Database=NotUsed;");
        services.AddSingleton<INetworkAddressClassifier, AllowLoopbackClassifier>();
        return services.BuildServiceProvider();
    }

    private static HttpEngineRequest Request(LoopbackServer server, string path = "/v1/items", ManifestPaging? paging = null, int cap = 1000, int timeout = 10, int maxBytes = 8 * 1024 * 1024, int? perMinute = null, IReadOnlyDictionary<string, string>? headers = null, string recordsPath = "/items", string? scope = null)
    {
        var operation = new ManifestOperation("list", "List", "Items", "Lists items.", "GET", "/items", recordsPath, Array.Empty<ManifestParameter>(), null, paging, null, null);
        return new HttpEngineRequest(server.Origin + "/v1", operation, headers ?? new Dictionary<string, string>(), server.Origin + path, cap, timeout, maxBytes, perMinute, scope);
    }

    private static string Page(int start, int count) => "{\"items\":[" + string.Join(',', Enumerable.Range(start, count).Select(i => "{\"id\":" + i + "}")) + "]}";

    /// <summary>A plain call reads the records from the declared path; the request that arrived carries only the manifest's static header and the platform's Accept headers (C11).</summary>
    [Fact]
    public async Task Get_ReadsRecords_AndSendsOnlyStaticAndPlatformHeaders()
    {
        await using var server = LoopbackServer.Json(Page(0, 3));
        await using var provider = Provider();

        var result = await provider.GetRequiredService<IHttpDefinitionEngine>().ExecuteAsync(
            Request(server, headers: new Dictionary<string, string> { ["X-Custom"] = "static-value" }), default);

        Assert.True(result.IsOk, result.ErrorMessage);
        Assert.Equal(3, result.Records.Count);
        var seen = Assert.Single(server.Requests);
        Assert.Equal("GET", seen.Method);
        Assert.Equal("/v1/items", seen.PathAndQuery);
        Assert.Equal("static-value", seen.Headers["X-Custom"]);
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Host", "X-Custom", "Accept", "Accept-Encoding", "User-Agent", "Connection" };
        Assert.All(seen.Headers.Keys, name => Assert.Contains(name, allowed));
        Assert.False(seen.Headers.ContainsKey("Authorization"));
        Assert.False(seen.Headers.ContainsKey("Cookie"));
        Assert.Equal("identity", seen.Headers["Accept-Encoding"]);
    }

    /// <summary>C31: a redirect is never followed: the call fails with REDIRECT_NOT_FOLLOWED and the server it pointed at saw nothing.</summary>
    [Fact]
    public async Task Redirect_IsNotFollowed()
    {
        await using var second = LoopbackServer.Json(Page(0, 1));
        await using var first = LoopbackServer.Start(async (context, _) =>
        {
            context.Response.StatusCode = 302;
            context.Response.RedirectLocation = second.Origin + "/v1/items";
            await Task.CompletedTask;
        });
        await using var provider = Provider();

        var result = await provider.GetRequiredService<IHttpDefinitionEngine>().ExecuteAsync(Request(first), default);

        Assert.Equal(DefinitionRunCodes.RedirectNotFollowed, result.ErrorCode);
        Assert.Empty(second.Requests);
    }

    /// <summary>C33: a Link rel=next chain over 20 pages stops at the page limit with the 1,000-record cap reached and the result truncated; a smaller cap stops at cap + 1.</summary>
    [Fact]
    public async Task LinkPaging_StopsAtThePageLimitAndTheCap()
    {
        await using var server = LoopbackServer.Start(async (context, seen) =>
        {
            var page = int.Parse(System.Web.HttpUtility.ParseQueryString(new Uri(context.Request.Url!, seen.PathAndQuery).Query)["page"] ?? "0");
            if (page < 19)
            {
                context.Response.Headers["Link"] = $"<http://localhost:{context.Request.Url!.Port}/v1/items?page={page + 1}>; rel=\"next\"";
            }

            await LoopbackServer.WriteAsync(context, 200, "application/json", Page(page * 100, 100));
        });
        await using var provider = Provider();
        var engine = provider.GetRequiredService<IHttpDefinitionEngine>();
        var paging = new ManifestPaging("link", null, null);

        var full = await engine.ExecuteAsync(Request(server, paging: paging), default);
        Assert.True(full.IsOk, full.ErrorMessage);
        Assert.Equal(10, full.Pages);
        Assert.Equal(1000, full.Records.Count);
        Assert.True(full.MoreAvailable);
        Assert.True(ResultShaper.Shape(full.Records, 1000, full.MoreAvailable).Truncated);

        var small = await engine.ExecuteAsync(Request(server, paging: paging, cap: 250), default);
        Assert.Equal(3, small.Pages);
        Assert.Equal(251, small.Records.Count);
        Assert.True(ResultShaper.Shape(small.Records, 250, small.MoreAvailable).Truncated);
        Assert.Equal(250, ResultShaper.Shape(small.Records, 250, small.MoreAvailable).RowCount);
    }

    /// <summary>C33: cursor paging reads the next cursor from the body and offset paging sends the running offset; both query values are encoded and stay on the base URL.</summary>
    [Fact]
    public async Task CursorAndOffsetPaging_FollowTheManifest()
    {
        await using var cursorServer = LoopbackServer.Start(async (context, seen) =>
        {
            var cursor = System.Web.HttpUtility.ParseQueryString(new Uri(context.Request.Url!, seen.PathAndQuery).Query)["cursor"];
            var body = cursor is null ? "{\"items\":[{\"id\":1},{\"id\":2}],\"next\":\"a b&c\"}" : "{\"items\":[{\"id\":3}],\"next\":null}";
            await LoopbackServer.WriteAsync(context, 200, "application/json", body);
        });
        await using var offsetServer = LoopbackServer.Start(async (context, seen) =>
        {
            var offset = int.Parse(System.Web.HttpUtility.ParseQueryString(new Uri(context.Request.Url!, seen.PathAndQuery).Query)["offset"] ?? "0");
            await LoopbackServer.WriteAsync(context, 200, "application/json", offset >= 4 ? "{\"items\":[]}" : Page(offset, 2));
        });
        await using var provider = Provider();
        var engine = provider.GetRequiredService<IHttpDefinitionEngine>();

        var byCursor = await engine.ExecuteAsync(Request(cursorServer, paging: new ManifestPaging("cursor", "cursor", "/next")), default);
        Assert.Equal(3, byCursor.Records.Count);
        Assert.Equal("/v1/items?cursor=a%20b%26c", cursorServer.Requests[1].PathAndQuery);

        var byOffset = await engine.ExecuteAsync(Request(offsetServer, paging: new ManifestPaging("offset", "offset", null)), default);
        Assert.Equal(4, byOffset.Records.Count);
        Assert.Equal(new[] { "/v1/items", "/v1/items?offset=2", "/v1/items?offset=4" }, offsetServer.Requests.Select(r => r.PathAndQuery).ToArray());
    }

    /// <summary>C33: a next link to another origin stops the call with PAGING_ORIGIN_MISMATCH and the other server saw nothing.</summary>
    [Fact]
    public async Task PagingLink_ToAnotherOrigin_IsRefused()
    {
        await using var other = LoopbackServer.Json(Page(0, 1));
        await using var server = LoopbackServer.Start(async (context, _) =>
        {
            context.Response.Headers["Link"] = $"<{other.Origin}/v1/items?page=2>; rel=\"next\"";
            await LoopbackServer.WriteAsync(context, 200, "application/json", Page(0, 5));
        });
        await using var provider = Provider();

        var result = await provider.GetRequiredService<IHttpDefinitionEngine>().ExecuteAsync(Request(server, paging: new ManifestPaging("link", null, null)), default);

        Assert.Equal(DefinitionRunCodes.PagingOriginMismatch, result.ErrorCode);
        Assert.Empty(other.Requests);
    }

    /// <summary>C33 (Q5): an upstream that would stream at least 256 MiB (the server is ready to send 288 MiB) is cut off at the 8 MiB cap as RESPONSE_TOO_LARGE, within a time bound and with the engine's allocation well under 32 MiB (the body is read as a capped stream, never buffered whole); a declared length over the cap is refused before any byte is read. Runs in the non-parallel "alloc" collection because it measures process-wide allocation.</summary>
    [Fact]
    public async Task OversizedBody_IsRefused_WithBoundedAllocation()
    {
        var chunk = new byte[64 * 1024];
        Array.Fill(chunk, (byte)'x');
        await using var chunked = LoopbackServer.Start(async (context, _) =>
        {
            context.Response.ContentType = "application/json";
            context.Response.SendChunked = true;
            try
            {
                for (var i = 0; i < 4608; i++) // 4,608 chunks of 64 KiB = 288 MiB; the engine stops reading long before the end
                {
                    await context.Response.OutputStream.WriteAsync(chunk);
                }
            }
            catch (Exception ex) when (ex is System.Net.HttpListenerException or IOException or ObjectDisposedException)
            {
                // The client closed the connection at the cap: exactly what the test expects.
            }
        });
        await using var declared = LoopbackServer.Start(async (context, _) =>
        {
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = 9 * 1024 * 1024;
            await context.Response.OutputStream.WriteAsync(chunk);
        });
        await using var provider = Provider();
        var engine = provider.GetRequiredService<IHttpDefinitionEngine>();
        await engine.ExecuteAsync(Request(chunked), default);
        GC.Collect();
        var before = GC.GetTotalAllocatedBytes(precise: true);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var streamed = await engine.ExecuteAsync(Request(chunked), default);
        clock.Stop();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

        Assert.Equal(DefinitionRunCodes.ResponseTooLarge, streamed.ErrorCode);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), $"took {clock.ElapsedMilliseconds} ms: the read must stop at the cap, not drain the stream");
        Assert.True(allocated < 32L * 1024 * 1024, $"allocated {allocated} bytes");
        Assert.Equal(DefinitionRunCodes.ResponseTooLarge, (await engine.ExecuteAsync(Request(declared), default)).ErrorCode);
    }

    /// <summary>C33: pages that are individually fast but together exceed the call budget end with TIMEOUT (the budget spans all pages); a single slow response does too.</summary>
    [Fact]
    public async Task SlowPages_ExceedTheBudget_AsTimeout()
    {
        await using var server = LoopbackServer.Start(async (context, seen) =>
        {
            await Task.Delay(400);
            var page = int.Parse(System.Web.HttpUtility.ParseQueryString(new Uri(context.Request.Url!, seen.PathAndQuery).Query)["page"] ?? "0");
            context.Response.Headers["Link"] = $"<http://localhost:{context.Request.Url!.Port}/v1/items?page={page + 1}>; rel=\"next\"";
            await LoopbackServer.WriteAsync(context, 200, "application/json", Page(page, 1));
        });
        await using var provider = Provider();

        var result = await provider.GetRequiredService<IHttpDefinitionEngine>().ExecuteAsync(Request(server, paging: new ManifestPaging("link", null, null), timeout: 1), default);

        Assert.Equal(DefinitionRunCodes.Timeout, result.ErrorCode);
        Assert.InRange(server.Requests.Count, 1, 4);
    }

    /// <summary>Content type, encoding, depth and records path rules: HTML, a gzip content-encoding, JSON deeper than 64 levels and a missing records path are each RESPONSE_NOT_JSON; a 500 is UPSTREAM_ERROR with the number only.</summary>
    [Fact]
    public async Task BadResponses_AreRefusedWithStableCodes()
    {
        await using var html = LoopbackServer.Start((c, _) => LoopbackServer.WriteAsync(c, 200, "text/html", "<html></html>"));
        await using var gzip = LoopbackServer.Start((c, _) => { c.Response.Headers["Content-Encoding"] = "gzip"; return LoopbackServer.WriteAsync(c, 200, "application/json", Page(0, 1)); });
        await using var deep = LoopbackServer.Json("{\"items\":" + new string('[', 80) + new string(']', 80) + "}");
        await using var missing = LoopbackServer.Json("{\"other\":[]}");
        await using var broken = LoopbackServer.Start((c, _) => LoopbackServer.WriteAsync(c, 500, "application/json", "{\"secret\":\"BODY-MARKER\"}"));
        await using var provider = Provider();
        var engine = provider.GetRequiredService<IHttpDefinitionEngine>();

        Assert.Equal(DefinitionRunCodes.ResponseNotJson, (await engine.ExecuteAsync(Request(html), default)).ErrorCode);
        Assert.Equal(DefinitionRunCodes.ResponseNotJson, (await engine.ExecuteAsync(Request(gzip), default)).ErrorCode);
        Assert.Equal(DefinitionRunCodes.ResponseNotJson, (await engine.ExecuteAsync(Request(deep), default)).ErrorCode);
        Assert.Equal(DefinitionRunCodes.ResponseNotJson, (await engine.ExecuteAsync(Request(missing), default)).ErrorCode);
        var failed = await engine.ExecuteAsync(Request(broken), default);
        Assert.Equal(DefinitionRunCodes.UpstreamError, failed.ErrorCode);
        Assert.DoesNotContain("BODY-MARKER", failed.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>Egress: a loopback target outside Development is refused by the fixed protections before any socket (the server sees nothing); the per-host rate limit and the per-host circuit breaker refuse further calls without touching the server.</summary>
    [Fact]
    public async Task Egress_LoopbackOutsideDevelopment_RateLimit_AndCircuitBreaker()
    {
        await using var server = LoopbackServer.Json(Page(0, 1));
        await using (var blocked = Provider(environment: "Production"))
        {
            var refused = await blocked.GetRequiredService<IHttpDefinitionEngine>().ExecuteAsync(Request(server), default);
            Assert.Equal(DefinitionRunCodes.HostNotAllowed, refused.ErrorCode);
            Assert.Empty(server.Requests);
        }

        await using var provider = Provider();
        var engine = provider.GetRequiredService<IHttpDefinitionEngine>();
        Assert.True((await engine.ExecuteAsync(Request(server, perMinute: 2), default)).IsOk);
        Assert.True((await engine.ExecuteAsync(Request(server, perMinute: 2), default)).IsOk);
        Assert.Equal(DefinitionRunCodes.RateLimited, (await engine.ExecuteAsync(Request(server, perMinute: 2), default)).ErrorCode);
        Assert.Equal(2, server.Requests.Count);

        await using var failing = LoopbackServer.Start((c, _) => LoopbackServer.WriteAsync(c, 503, "application/json", "{}"));
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(DefinitionRunCodes.UpstreamError, (await engine.ExecuteAsync(Request(failing), default)).ErrorCode);
        }

        var open = await engine.ExecuteAsync(Request(failing), default);
        Assert.Equal(DefinitionRunCodes.RateLimited, open.ErrorCode);
        Assert.Equal(3, failing.Requests.Count);
        Assert.True((await engine.ExecuteAsync(Request(server), default)).IsOk, "another host's circuit is unaffected");
    }

    /// <summary>S3: the circuit breaker and the rate window are keyed by tenant plus host and port: tenant A tripping both on a shared host leaves tenant B's calls to the same host untouched.</summary>
    [Fact]
    public async Task BreakerAndRateLimit_ArePerTenant()
    {
        await using var provider = Provider();
        var engine = provider.GetRequiredService<IHttpDefinitionEngine>();
        var tenantA = Guid.NewGuid().ToString("D");
        var tenantB = Guid.NewGuid().ToString("D");

        await using var shared = LoopbackServer.Json(Page(0, 1));
        Assert.True((await engine.ExecuteAsync(Request(shared, perMinute: 2, scope: tenantA), default)).IsOk);
        Assert.True((await engine.ExecuteAsync(Request(shared, perMinute: 2, scope: tenantA), default)).IsOk);
        Assert.Equal(DefinitionRunCodes.RateLimited, (await engine.ExecuteAsync(Request(shared, perMinute: 2, scope: tenantA), default)).ErrorCode);
        Assert.True((await engine.ExecuteAsync(Request(shared, perMinute: 2, scope: tenantB), default)).IsOk, "tenant B has its own window for the same host");
        Assert.Equal(3, shared.Requests.Count);

        await using var failing = LoopbackServer.Start((c, _) => LoopbackServer.WriteAsync(c, 503, "application/json", "{}"));
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(DefinitionRunCodes.UpstreamError, (await engine.ExecuteAsync(Request(failing, scope: tenantA), default)).ErrorCode);
        }

        Assert.Equal(DefinitionRunCodes.RateLimited, (await engine.ExecuteAsync(Request(failing, scope: tenantA), default)).ErrorCode);
        Assert.Equal(3, failing.Requests.Count);
        Assert.Equal(DefinitionRunCodes.UpstreamError, (await engine.ExecuteAsync(Request(failing, scope: tenantB), default)).ErrorCode);
        Assert.Equal(4, failing.Requests.Count); // tenant B's circuit was closed, so its call reached the upstream
    }

    /// <summary>The connect-time check still applies to the definition client: outside Development the production classifier refuses loopback (there is no list that could allow it).</summary>
    [Fact]
    public async Task ProductionClassifier_RefusesLoopbackOutsideDevelopment()
    {
        await using var server = LoopbackServer.Json(Page(0, 1));
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(new TestHostEnvironment("Production"));
        services.AddAgentToolkit(configuration, "Server=.;Database=NotUsed;");
        await using var provider = services.BuildServiceProvider();

        var result = await provider.GetRequiredService<IHttpDefinitionEngine>().ExecuteAsync(Request(server), default);

        Assert.Equal(DefinitionRunCodes.HostNotAllowed, result.ErrorCode);
        Assert.Empty(server.Requests);
    }
}
