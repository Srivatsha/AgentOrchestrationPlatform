// File: TelemetryEdgeTests.cs
// Security tests of the trace edge and propagation (build-opentelemetry security controls T1, T3, T4, T11), on a real ASP.NET Core
// host (TestServer) running the real adapter, and a real HttpClient talking to a loopback listener:
//   T1  no baggage header (and no tracestate) leaves the process on an outbound HttpClient call, and inbound baggage is dropped;
//   T3  a public request's traceparent (chosen trace id, sampled flag 01) neither becomes the run's trace id nor forces sampling,
//       and is kept only as a link; /internal/v1 still continues the parent;
//   T4  an inbound tracestate is dropped; traceparent can be limited to an allow-list of hosts;
//   T11 a 401 or 404 is not an Error span (so it cannot flood the error-promoting processor), a 500 is.

using System.Diagnostics;
using System.Net;
using System.Text.Json;
using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.Observability.Infrastructure.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;

namespace AgentPlatform.Observability.OpenTelemetry.Tests;

/// <summary>A running test web host with the adapter and the public trace edge.</summary>
public sealed class EdgeHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly List<Activity> _spans;

    /// <summary>The header the stand-in service check looks for.</summary>
    public const string ServiceHeader = "x-test-service";

    /// <summary>The client talking to the in-memory server.</summary>
    public HttpClient Client { get; }

    /// <summary>Wraps the started app and its span list, and builds the in-memory client.</summary>
    private EdgeHost(WebApplication app, List<Activity> spans)
    {
        _app = app;
        _spans = spans;
        Client = app.GetTestClient();
    }

    /// <summary>
    /// Starts the host.
    /// </summary>
    /// <param name="ratio">The head-sampling ratio for new traces.</param>
    /// <returns>The running host.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Build a TestServer web host with AddObservability and AddPlatformTelemetry plus an in-memory span exporter.
    /// 2. Install the public trace edge first, as the Platform API does.
    /// 3. Map /api/v1/* (public) and /internal/v1/* (trusted) endpoints that report the ambient trace context and return fixed statuses.
    /// </remarks>
    public static async Task<EdgeHost> StartAsync(double ratio)
    {
        var spans = new List<Activity>();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Observability:Otlp:SamplingRatio"] = ratio.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Observability:GeneralTraceExporter"] = "Null",
            ["Observability:LlmSpanExporter"] = "Null",
        });
        builder.Services.AddObservability(builder.Configuration);
        builder.Services.AddPlatformTelemetry(builder.Configuration);
        builder.Services.AddOpenTelemetry().WithTracing(t => t.AddInMemoryExporter(spans));
        var app = builder.Build();
        // Stand-in for the Platform API's authenticated-service check: a request carrying this header counts as a service caller.
        app.UsePublicTraceEdge(ctx => Task.FromResult(ctx.Request.Headers.ContainsKey(ServiceHeader)));
        foreach (var prefix in new[] { "/api/v1", "/internal/v1" })
        {
            app.MapGet(prefix + "/ctx", () =>
            {
                TraceContextCarrier.Capture(out var traceParent, out var traceState);
                return Results.Json(new
                {
                    traceParent,
                    traceState,
                    activityTraceState = Activity.Current?.TraceStateString,
                    baggageCount = Activity.Current?.Baggage.Count() ?? -1,
                });
            });
            app.MapGet(prefix + "/notfound", () => Results.NotFound());
            app.MapGet(prefix + "/unauth", () => Results.Unauthorized());
            app.MapGet(prefix + "/boom", () => Results.StatusCode(500));
        }

        await app.StartAsync();
        _ = app.Services.GetRequiredService<TracerProvider>();
        return new EdgeHost(app, spans);
    }

    /// <summary>The spans the pipeline exported so far (flushes first).</summary>
    /// <returns>A snapshot of the exported spans.</returns>
    public IReadOnlyList<Activity> Exported()
    {
        _app.Services.GetRequiredService<TracerProvider>().ForceFlush(5000);
        lock (_spans)
        {
            return _spans.ToList();
        }
    }

    /// <summary>Sends a GET with optional headers and returns the parsed JSON body.</summary>
    /// <param name="path">The request path.</param>
    /// <param name="headers">Headers to send.</param>
    /// <returns>The JSON body of the response.</returns>
    public async Task<JsonElement> GetContextAsync(string path, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        using var response = await Client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        await Task.Delay(200); // the server span ends just after the response is written
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    /// <summary>Sends a GET with optional headers and returns only the status code.</summary>
    /// <param name="path">The request path.</param>
    /// <param name="headers">Headers to send.</param>
    /// <returns>The response status code.</returns>
    public async Task<HttpStatusCode> GetStatusAsync(string path, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        using var response = await Client.SendAsync(request);
        await Task.Delay(200); // the server span ends just after the response is written
        return response.StatusCode;
    }

    /// <summary>Stops the host.</summary>
    /// <returns>A task that completes when the host is disposed.</returns>
    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>Trace edge and propagation security tests.</summary>
public sealed class TelemetryEdgeTests
{
    private const string ChosenTraceId = "0af7651916cd43dd8448eb211c80319c";
    private const string ChosenSpanId = "b7ad6b7169203331";
    private static readonly (string, string) SampledParent = ("traceparent", $"00-{ChosenTraceId}-{ChosenSpanId}-01");

    /// <summary>Returns the trace id field of a traceparent.</summary>
    private static string TraceIdOf(string traceParent) => traceParent.Split('-')[1];

    /// <summary>Returns the trace flags field of a traceparent.</summary>
    private static string FlagsOf(string traceParent) => traceParent.Split('-')[3];

    /// <summary>T3: a public request cannot choose the run's trace id or force sampling; its context is only a link.</summary>
    [Fact]
    public async Task PublicRoute_DoesNotAdoptCallerTraceIdOrSampledFlag_OnlyLinksIt()
    {
        await using var host = await EdgeHost.StartAsync(ratio: 0.0);
        var body = await host.GetContextAsync("/api/v1/ctx", SampledParent);

        var traceParent = body.GetProperty("traceParent").GetString()!;
        Assert.NotEqual(ChosenTraceId, TraceIdOf(traceParent));
        Assert.Equal("00", FlagsOf(traceParent));
        Assert.DoesNotContain(host.Exported(), s => s.TraceId.ToString() == ChosenTraceId);
        Assert.Empty(host.Exported());
    }

    /// <summary>T3: at ratio 1 the public request span is a new root in the platform's trace, with a link carrying the supplied context.</summary>
    [Fact]
    public async Task PublicRoute_RootSpan_HasLinkToSuppliedContext_AndNewTraceId()
    {
        await using var host = await EdgeHost.StartAsync(ratio: 1.0);
        var body = await host.GetContextAsync("/api/v1/ctx", SampledParent);

        var traceParent = body.GetProperty("traceParent").GetString()!;
        Assert.NotEqual(ChosenTraceId, TraceIdOf(traceParent));
        Assert.Equal("01", FlagsOf(traceParent));

        var spans = host.Exported();
        Assert.DoesNotContain(spans, s => s.TraceId.ToString() == ChosenTraceId);
        var root = Assert.Single(spans, s => s.Kind == ActivityKind.Server);
        Assert.Equal(TelemetryNames.PublicRequestActivity, root.OperationName);
        Assert.Equal(default, root.ParentSpanId);
        Assert.Equal(TraceIdOf(traceParent), root.TraceId.ToString());
        var link = Assert.Single(root.Links);
        Assert.Equal(ChosenTraceId, link.Context.TraceId.ToString());
        Assert.Equal(ChosenSpanId, link.Context.SpanId.ToString());
    }

    /// <summary>NB-1: an unauthenticated /internal/v1 caller cannot choose the trace id or force sampling; it is re-rooted with a link.</summary>
    [Fact]
    public async Task InternalRoute_AnonymousCaller_IsReRootedWithLink_AndCannotForceSampling()
    {
        await using var host = await EdgeHost.StartAsync(ratio: 0.0);
        var body = await host.GetContextAsync("/internal/v1/ctx", SampledParent);

        var traceParent = body.GetProperty("traceParent").GetString()!;
        Assert.NotEqual(ChosenTraceId, TraceIdOf(traceParent));
        Assert.Equal("00", FlagsOf(traceParent));
        Assert.Empty(host.Exported());

        await using var all = await EdgeHost.StartAsync(ratio: 1.0);
        await all.GetContextAsync("/internal/v1/ctx", SampledParent);
        var root = Assert.Single(all.Exported(), s => s.Kind == ActivityKind.Server);
        Assert.Equal(TelemetryNames.PublicRequestActivity, root.OperationName);
        Assert.Equal(ChosenTraceId, Assert.Single(root.Links).Context.TraceId.ToString());
    }

    /// <summary>T3 positive: /internal/v1 continues the supplied parent for an authenticated service caller (the Runner calling the Platform API keeps one trace).</summary>
    [Fact]
    public async Task InternalRoute_ServiceCaller_ContinuesTheParent()
    {
        await using var host = await EdgeHost.StartAsync(ratio: 0.0);
        var body = await host.GetContextAsync("/internal/v1/ctx", SampledParent, (EdgeHost.ServiceHeader, "1"));

        var traceParent = body.GetProperty("traceParent").GetString()!;
        Assert.Equal(ChosenTraceId, TraceIdOf(traceParent));
        Assert.Equal("01", FlagsOf(traceParent));
        Assert.Contains(host.Exported(), s => s.TraceId.ToString() == ChosenTraceId && s.Kind == ActivityKind.Server);
    }

    /// <summary>T1/T4 inbound: baggage and tracestate headers are dropped at the edge on public and internal routes alike.</summary>
    [Theory]
    [InlineData("/api/v1/ctx")]
    [InlineData("/internal/v1/ctx")]
    public async Task InboundBaggageAndTracestate_AreDropped(string path)
    {
        await using var host = await EdgeHost.StartAsync(ratio: 1.0);
        var body = await host.GetContextAsync(path, SampledParent, ("baggage", "tenant.id=evil,run.id=forged"), ("tracestate", "vendor=free-text-from-client"));

        Assert.Equal(0, body.GetProperty("baggageCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("traceState").ValueKind);
        Assert.True(string.IsNullOrEmpty(body.GetProperty("activityTraceState").GetString()));
        foreach (var span in host.Exported())
        {
            Assert.Empty(span.Baggage);
            Assert.True(string.IsNullOrEmpty(span.TraceStateString));
        }
    }

    /// <summary>T11: 401 and 404 are not Error spans, so they cannot be promoted into export; a 500 is an Error span and is kept.</summary>
    [Theory]
    [InlineData("/api/v1/notfound", true)]
    [InlineData("/api/v1/unauth", true)]
    [InlineData("/internal/v1/notfound", false)]
    [InlineData("/internal/v1/unauth", false)]
    public async Task ClientErrors_AreNotErrorSpans_AndAreNotPromoted(string path, bool withTraceParent)
    {
        await using var low = await EdgeHost.StartAsync(ratio: 0.0);
        _ = withTraceParent ? await low.GetStatusAsync(path, SampledParent) : await low.GetStatusAsync(path);
        Assert.DoesNotContain(low.Exported(), s => s.Kind == ActivityKind.Server && s.TraceId.ToString() != ChosenTraceId);

        await using var all = await EdgeHost.StartAsync(ratio: 1.0);
        _ = withTraceParent ? await all.GetStatusAsync(path, SampledParent) : await all.GetStatusAsync(path);
        var server = Assert.Single(all.Exported(), s => s.Kind == ActivityKind.Server);
        Assert.NotEqual(ActivityStatusCode.Error, server.Status);
    }

    /// <summary>T11: a 5xx response is an Error span and is exported even at ratio zero, on a public route.</summary>
    [Fact]
    public async Task ServerError_IsAnErrorSpan_AndIsKept()
    {
        await using var host = await EdgeHost.StartAsync(ratio: 0.0);
        await host.GetStatusAsync("/api/v1/boom", SampledParent);

        var server = Assert.Single(host.Exported(), s => s.Kind == ActivityKind.Server);
        Assert.Equal(ActivityStatusCode.Error, server.Status);
        Assert.NotEqual(ChosenTraceId, server.TraceId.ToString());
    }

    /// <summary>T12: client address and user agent are not on exported server spans.</summary>
    [Fact]
    public async Task ServerSpans_DoNotCarryClientAddressOrUserAgent()
    {
        await using var host = await EdgeHost.StartAsync(ratio: 1.0);
        await host.GetStatusAsync("/internal/v1/notfound", ("User-Agent", "sentinel-agent/9.9"), (EdgeHost.ServiceHeader, "1"));
        await host.GetStatusAsync("/api/v1/notfound", SampledParent, ("User-Agent", "sentinel-agent/9.9"));

        var spans = host.Exported().Where(s => s.Kind == ActivityKind.Server).ToList();
        Assert.NotEmpty(spans);
        foreach (var span in spans)
        {
            Assert.Null(span.GetTagItem(TelemetryAttributeNames.ClientAddress));
            Assert.Null(span.GetTagItem(TelemetryAttributeNames.UserAgentOriginal));
            Assert.DoesNotContain("sentinel-agent", string.Join(',', span.TagObjects.Select(t => t.Value)));
        }
    }

    /// <summary>
    /// T1 outbound: a real HttpClient call made inside a platform span that carries baggage and a tracestate sends a traceparent and
    /// neither a baggage nor a tracestate header. The propagator is process wide, so this holds for the provider clients, the tool
    /// connectors and the Vault client alike.
    /// </summary>
    [Fact]
    public async Task OutboundHttpCall_SendsTraceparentOnly_NoBaggageNoTracestate()
    {
        using var harness = TelemetryHarness.Create();
        using var listener = LoopbackListener.Start();
        var received = listener.NextRequestAsync();

        using (var span = PlatformTelemetry.Source.StartActivity("node"))
        {
            Assert.NotNull(span);
            span!.AddBaggage(TelemetryAttributeNames.PlatformRunId, "run-baggage-sentinel");
            span.AddBaggage(TelemetryAttributeNames.PlatformTenantId, "tenant-baggage-sentinel");
            span.TraceStateString = "vendor=tracestate-sentinel";
            using var client = new HttpClient();
            using var response = await client.GetAsync(listener.Url + "provider/v1/chat?token=SECRET");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var headers = await received;
        Assert.Contains("traceparent", headers.Keys);
        Assert.DoesNotContain("baggage", headers.Keys);
        Assert.DoesNotContain("tracestate", headers.Keys);
        Assert.DoesNotContain("sentinel", string.Join(';', headers.Select(h => h.Key + "=" + h.Value)));
    }

    /// <summary>T4: with an allow-list configured, traceparent goes only to loopback and listed hosts; with none, to every host.</summary>
    [Fact]
    public void Propagator_LimitsTraceparentToAllowedHosts()
    {
        using var source = new ActivitySource("propagator-test");
        using var listener = new ActivityListener { ShouldListenTo = s => s.Name == "propagator-test", Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData };
        ActivitySource.AddActivityListener(listener);
        using var activity = source.StartActivity("a")!;

        static bool Sends(PlatformContextPropagator propagator, Activity activity, string url)
        {
            var sent = false;
            propagator.Inject(activity, new HttpRequestMessage(HttpMethod.Get, url), (_, name, _) => sent |= name == "traceparent");
            return sent;
        }

        var open = new PlatformContextPropagator();
        var strict = new PlatformContextPropagator(new[] { "platform.internal.example" });
        Assert.True(Sends(open, activity, "https://api.provider.example/v1"));
        Assert.True(Sends(strict, activity, "https://platform.internal.example/x"));
        Assert.True(Sends(strict, activity, "http://127.0.0.1:5000/x"));
        Assert.False(Sends(strict, activity, "https://api.provider.example/v1"));
        Assert.False(Sends(strict, activity, "https://tenant-tools.example/hook"));
    }
}

/// <summary>A minimal loopback HTTP listener that records the headers of the next request and answers 200.</summary>
public sealed class LoopbackListener : IDisposable
{
    private readonly HttpListener _listener;

    /// <summary>The base URL of the listener, ending with a slash.</summary>
    public string Url { get; }

    /// <summary>Wraps the started listener and its URL.</summary>
    private LoopbackListener(HttpListener listener, string url)
    {
        _listener = listener;
        Url = url;
    }

    /// <summary>
    /// Starts a listener on the first free port in 8640-8699 (the range this chunk may use).
    /// </summary>
    /// <returns>The started listener.</returns>
    public static LoopbackListener Start()
    {
        for (var port = 8640; port < 8700; port++)
        {
            var listener = new HttpListener();
            var url = $"http://127.0.0.1:{port}/";
            listener.Prefixes.Add(url);
            try
            {
                listener.Start();
                return new LoopbackListener(listener, url);
            }
            catch (HttpListenerException)
            {
                listener.Close();
            }
        }

        throw new InvalidOperationException("No free port in 8640-8699.");
    }

    /// <summary>Waits for one request and returns its header names and values (lower-case names).</summary>
    /// <returns>The request headers.</returns>
    public async Task<Dictionary<string, string>> NextRequestAsync()
    {
        var context = await _listener.GetContextAsync();
        var headers = context.Request.Headers.AllKeys.Where(k => k is not null).ToDictionary(k => k!.ToLowerInvariant(), k => context.Request.Headers[k] ?? string.Empty);
        context.Response.StatusCode = 200;
        context.Response.Close();
        return headers;
    }

    /// <summary>Stops the listener.</summary>
    public void Dispose() => _listener.Close();
}
