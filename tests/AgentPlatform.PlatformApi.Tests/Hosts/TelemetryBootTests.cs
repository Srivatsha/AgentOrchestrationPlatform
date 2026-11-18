// File: TelemetryBootTests.cs
// build-opentelemetry: the real Platform API host starts and serves with no OTLP endpoint configured, whether the exporter is unset, Null,
// File, or Otlp without an endpoint (nothing is exported and nothing fails), and the SDK providers behind the one AddPlatformTelemetry
// call really exist in each case. The host reads Observability settings from configuration only; no committed dev appsettings sets an
// endpoint, which this test also checks.

using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>Host boot tests for the telemetry registration.</summary>
[Collection(PlatformHostCollection.Name)]
public sealed class TelemetryBootTests
{
    /// <summary>The Platform API starts, builds both SDK providers and answers its health check for each no-endpoint configuration.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("Null")]
    [InlineData("File")]
    [InlineData("Otlp")]
    public async Task PlatformApi_Starts_WithNoOtlpEndpoint(string? exporter)
    {
        using var factory = new PlatformHostFactory(backgroundServices: false);
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
        {
            var settings = new Dictionary<string, string?> { ["Observability:GeneralTraceExporter"] = "Null", ["Observability:LlmSpanExporter"] = "Null" };
            if (exporter is not null)
            {
                settings["Observability:Exporter"] = exporter;
            }

            config.AddInMemoryCollection(settings);
        }));

        Assert.NotNull(host.Services.GetRequiredService<TracerProvider>());
        Assert.NotNull(host.Services.GetRequiredService<MeterProvider>());
        using var client = host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
    }

    /// <summary>
    /// T6: the Platform API booted with an OTLP endpoint and a header value, then used, writes that value to no log line, span, metric or SDK
    /// diagnostic event. (ILogger output at Trace is what NLog renders; the capture sees every message and its structured properties.)
    /// </summary>
    [Fact]
    public async Task PlatformApi_OtlpHeaderValue_NeverAppearsInLogsSpansOrMetrics()
    {
        const string sentinel = "SENTINEL-OTLP-123";
        using var capture = new SentinelCapture();
        using var factory = new PlatformHostFactory(backgroundServices: false);
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Observability:Exporter"] = "Otlp",
                ["Observability:Otlp:Endpoint"] = "http://127.0.0.1:8698",
                ["Observability:Otlp:Protocol"] = "http/protobuf",
                ["Observability:Otlp:Headers"] = "api_key=" + sentinel,
                ["Observability:GeneralTraceExporter"] = "Null",
                ["Observability:LlmSpanExporter"] = "Null",
            }));
            builder.ConfigureServices(capture.Attach);
        });

        using var client = host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        await client.GetAsync("/api/v1/telemetry-secret-probe");
        host.Services.GetRequiredService<TracerProvider>().ForceFlush(3000);
        host.Services.GetRequiredService<MeterProvider>().ForceFlush(3000);
        await Task.Delay(300);

        Assert.True(capture.LogCount() > 0, "the capture must have seen log output");
        Assert.DoesNotContain(sentinel, capture.AllText());
    }

    /// <summary>
    /// T3 at the real host: a caller-supplied traceparent on a public route does not choose the trace id (a new root with a link starts
    /// instead). On /internal/v1 an ANONYMOUS caller is re-rooted the same way (NB-1: it cannot force sampling or splice spans), while a
    /// request with a valid service token continues the supplied parent.
    /// </summary>
    [Fact]
    public async Task PlatformApi_PublicRouteStartsNewRootWithLink_InternalRouteContinuesParent()
    {
        const string traceId = "1af7651916cd43dd8448eb211c80319c";
        const string spanId = "c7ad6b7169203331";
        var stopped = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                lock (stopped)
                {
                    stopped.Add(a);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        using var factory = new PlatformHostFactory(backgroundServices: false);
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["Observability:GeneralTraceExporter"] = "Null", ["Observability:LlmSpanExporter"] = "Null" })));
        using var client = host.CreateClient();

        async Task SendAsync(string path, string? bearer = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.TryAddWithoutValidation("traceparent", $"00-{traceId}-{spanId}-01");
            if (bearer is not null)
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + bearer);
            }

            await client.SendAsync(request);
            await Task.Delay(300);
        }

        await SendAsync("/api/v1/telemetry-edge-probe");
        List<Activity> snapshot;
        lock (stopped)
        {
            snapshot = stopped.ToList();
        }

        var root = Assert.Single(snapshot, a => a.OperationName == "http.server.public");
        Assert.NotEqual(traceId, root.TraceId.ToString());
        Assert.Equal(traceId, Assert.Single(root.Links).Context.TraceId.ToString());

        lock (stopped)
        {
            stopped.Clear();
        }

        // Anonymous internal call: re-rooted with a link, the chosen trace id is not adopted.
        await SendAsync("/internal/v1/telemetry-edge-probe");
        lock (stopped)
        {
            snapshot = stopped.ToList();
        }

        var anonymousRoot = Assert.Single(snapshot, a => a.OperationName == "http.server.public");
        Assert.NotEqual(traceId, anonymousRoot.TraceId.ToString());
        Assert.Equal(traceId, Assert.Single(anonymousRoot.Links).Context.TraceId.ToString());

        lock (stopped)
        {
            stopped.Clear();
        }

        // Valid service token: the parent is continued (one trace across the Runner and the Platform API).
        await SendAsync("/internal/v1/telemetry-edge-probe", PlatformHostFactory.MintServiceToken());
        lock (stopped)
        {
            snapshot = stopped.ToList();
        }

        Assert.DoesNotContain(snapshot, a => a.OperationName == "http.server.public");
        Assert.Contains(snapshot, a => a.Kind == ActivityKind.Server && a.TraceId.ToString() == traceId);
    }

    /// <summary>
    /// NB-1: a VALID USER token (not a service token) on /internal/v1 with a caller-chosen traceparent is still re-rooted: a new trace id
    /// plus a link to the supplied context; the parent is not continued.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Mint a user token with the host's own dev token issuer (a real signed user JWT the user scheme accepts).
    /// 2. Call /internal/v1 with that bearer and a chosen traceparent.
    /// 3. Assert one http.server.public root exists with a new trace id and a link to the chosen one, and no server span joined it.
    /// </remarks>
    [Fact]
    public async Task PlatformApi_InternalRoute_WithUserToken_IsReRooted()
    {
        const string traceId = "2bf7651916cd43dd8448eb211c80319d";
        const string spanId = "d7ad6b7169203332";
        var stopped = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                lock (stopped)
                {
                    stopped.Add(a);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        using var factory = new PlatformHostFactory(backgroundServices: false);
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["Observability:GeneralTraceExporter"] = "Null", ["Observability:LlmSpanExporter"] = "Null" })));
        using var client = host.CreateClient();
        var userToken = host.Services.GetRequiredService<AgentPlatform.WebApiGateway.Api.Auth.DevTokenIssuer>()
            .IssueToken(Guid.NewGuid(), Guid.NewGuid()).Token;

        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/v1/telemetry-edge-probe");
        request.Headers.TryAddWithoutValidation("traceparent", $"00-{traceId}-{spanId}-01");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + userToken);
        await client.SendAsync(request);
        await Task.Delay(300);

        List<Activity> snapshot;
        lock (stopped)
        {
            snapshot = stopped.ToList();
        }

        var root = Assert.Single(snapshot, a => a.OperationName == "http.server.public");
        Assert.NotEqual(traceId, root.TraceId.ToString());
        Assert.Equal(traceId, Assert.Single(root.Links).Context.TraceId.ToString());
        Assert.DoesNotContain(snapshot, a => a.Kind == ActivityKind.Server && a.IsAllDataRequested && a.TraceId.ToString() == traceId);
    }

    /// <summary>No committed appsettings file of the three hosts sets an OTLP endpoint, headers or an Exporter value.</summary>
    [Fact]
    public void CommittedAppSettings_SetNoOtlpEndpointOrHeaders()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !root.GetFiles("AgentOrchestrationPlatform.sln").Any())
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        foreach (var host in new[] { "AgentPlatform.PlatformApi", "AgentPlatform.AgentRunner.Worker", "AgentPlatform.CredentialBroker.Api" })
        {
            foreach (var file in Directory.GetFiles(Path.Combine(root!.FullName, "src", host.Split('.')[1], host), "appsettings*.json"))
            {
                var text = File.ReadAllText(file);
                Assert.DoesNotContain("\"Endpoint\"", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("\"Otlp\"", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("\"Exporter\"", text, StringComparison.Ordinal);
                Assert.DoesNotContain("4317", text);
            }
        }
    }
}
