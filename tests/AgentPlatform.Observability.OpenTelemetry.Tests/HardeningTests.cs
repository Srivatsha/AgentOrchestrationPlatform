// File: HardeningTests.cs
// Review-cycle hardening tests of the OpenTelemetry adapter (build-opentelemetry):
//   B-1  the exporters' named HttpClients have no logging handler at all, so Trace-level request-header logging cannot expose an OTLP key;
//   NB-7 every OTHER named HttpClient (Vault, LLM providers) has its logged header values redacted, even when the level is Trace;
//   NB-3 OTEL_EXPORTER_OTLP_HEADERS cannot reach a plain-http remote endpoint (headers are explicitly cleared);
//   NB-8a span events named "exception" are dropped by the sanitizing processor even if instrumentation records them.

using System.Diagnostics;
using System.Net;
using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.Observability.Infrastructure.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

namespace AgentPlatform.Observability.OpenTelemetry.Tests;

/// <summary>Adapter hardening tests (see the file header).</summary>
public sealed class HardeningTests
{
    private const string Secret = "HARDENING-SECRET-9f2c";

    private sealed class OkHandler : HttpMessageHandler
    {
        /// <summary>Answers every request with 200.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }

    /// <summary>Sends one request carrying a secret header through a named client of a Trace-level host and returns what was logged.</summary>
    /// <param name="clientName">The named client.</param>
    /// <param name="header">The header name carrying the secret.</param>
    /// <returns>Every captured log line.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Build a host with a Trace-level capturing logger and the real AddPlatformTelemetry registrations.
    /// 2. Register the named client with a stub primary handler (no network).
    /// 3. Send a request with the secret header and return the captured lines.
    /// </remarks>
    private static async Task<IReadOnlyList<string>> SendAndCaptureAsync(string clientName, string header)
    {
        var capture = new CapturingLoggerProvider();
        using var harness = TelemetryHarness.Create(
            new Dictionary<string, string?> { ["Observability:GeneralTraceExporter"] = "Null", ["Observability:LlmSpanExporter"] = "Null" },
            services =>
            {
                services.AddLogging(logging =>
                {
                    logging.SetMinimumLevel(LogLevel.Trace);
                    logging.AddProvider(capture);
                });
                services.AddHttpClient(clientName).ConfigurePrimaryHttpMessageHandler(() => new OkHandler());
            });
        var client = harness.Provider.GetRequiredService<IHttpClientFactory>().CreateClient(clientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://stub.invalid/x");
        request.Headers.TryAddWithoutValidation(header, Secret);
        using var response = await client.SendAsync(request);
        return capture.Lines;
    }

    /// <summary>NB-7: an arbitrary named client logs its request headers at Trace with the values redacted.</summary>
    [Theory]
    [InlineData("X-Vault-Token")]
    [InlineData("Authorization")]
    [InlineData("x-api-key")]
    public async Task ArbitraryNamedClient_HeaderValuesAreRedactedInTraceLogs(string header)
    {
        var lines = await SendAndCaptureAsync("some-provider", header);

        Assert.Contains(lines, l => l.Contains(header, StringComparison.OrdinalIgnoreCase)); // the header is logged...
        Assert.DoesNotContain(Secret, string.Join('\n', lines)); // ...but never its value
    }

    /// <summary>B-1: the three exporter clients have no logger handlers at all, so they log nothing even at Trace.</summary>
    [Theory]
    [InlineData("OtlpTraceExporter")]
    [InlineData("OtlpMetricExporter")]
    [InlineData("OtlpLogExporter")]
    public async Task ExporterClients_LogNothing_EvenAtTrace(string clientName)
    {
        var lines = await SendAndCaptureAsync(clientName, "api-key");

        Assert.DoesNotContain(lines, l => l.Contains("System.Net.Http.HttpClient." + clientName, StringComparison.Ordinal));
        Assert.DoesNotContain(Secret, string.Join('\n', lines));
    }

    private sealed class SpyHandler : HttpMessageHandler
    {
        private readonly List<string> _sink;

        /// <summary>Creates a handler that records requests into the given list.</summary>
        public SpyHandler(List<string> sink) => _sink = sink;

        /// <summary>Records the request and answers 200 (asynchronous path).</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Record(request));

        /// <summary>Records the request and answers 200 (synchronous path).</summary>
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => Record(request);

        /// <summary>
        /// Records the request path and whether it carried the api-key header (never the value), then answers 200.
        /// </summary>
        /// <remarks>
        /// Steps:
        /// 1. Under the lock add "path|key" or "path|nokey".
        /// 2. Return an empty 200.
        /// </remarks>
        private HttpResponseMessage Record(HttpRequestMessage request)
        {
            lock (_sink)
            {
                _sink.Add(request.RequestUri!.AbsolutePath + "|" + (request.Headers.Contains("api-key") ? "key" : "nokey"));
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Array.Empty<byte>()) };
        }
    }

    /// <summary>
    /// B-1 positive canary: the REAL OTLP exporters (grpc and http/protobuf, traces and metrics) resolve their HttpClient from the factory under
    /// the names the adapter strips (a spy handler on those names sees the api-key header), and with a Trace-level logger nothing is logged for them.
    /// </summary>
    [Theory]
    [InlineData("http/protobuf")]
    [InlineData("grpc")]
    public async Task RealExporters_UseTheStrippedClientNames_AndLogNothing(string protocol)
    {
        var capture = new CapturingLoggerProvider();
        var sink = new List<string>();
        using var harness = TelemetryHarness.Create(
            new Dictionary<string, string?>
            {
                ["Observability:Exporter"] = "Otlp",
                ["Observability:Otlp:Endpoint"] = "http://127.0.0.1:8695",
                ["Observability:Otlp:Protocol"] = protocol,
                ["Observability:Otlp:Headers"] = "api-key=" + Secret,
                ["Observability:Otlp:SamplingRatio"] = "1",
                ["Observability:GeneralTraceExporter"] = "Null",
                ["Observability:LlmSpanExporter"] = "Null",
            },
            services =>
            {
                services.AddLogging(logging =>
                {
                    logging.SetMinimumLevel(LogLevel.Trace);
                    logging.AddProvider(capture);
                });
                foreach (var name in new[] { "OtlpTraceExporter", "OtlpMetricExporter" })
                {
                    services.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => new SpyHandler(sink));
                }
            });
        using (var span = PlatformTelemetry.Source.StartActivity("canary"))
        {
            Assert.NotNull(span);
        }

        PlatformTelemetry.RecordRun("succeeded", TimeSpan.FromSeconds(1));
        harness.Provider.GetRequiredService<global::OpenTelemetry.Trace.TracerProvider>().ForceFlush(5000);
        harness.Provider.GetRequiredService<global::OpenTelemetry.Metrics.MeterProvider>().ForceFlush(5000);
        await Task.Delay(300);

        string[] seen;
        lock (sink)
        {
            seen = sink.ToArray();
        }

        if (protocol == "http/protobuf")
        {
            Assert.Contains(seen, x => x.EndsWith("|key", StringComparison.Ordinal) && x.Contains("Trace", StringComparison.OrdinalIgnoreCase)); // trace export went through the named client
            Assert.Contains(seen, x => x.EndsWith("|key", StringComparison.Ordinal) && x.Contains("Metrics", StringComparison.OrdinalIgnoreCase)); // metric export too
        }
        // gRPC exporters build their own handler (not the factory), so only the http/protobuf path is observable through the spy; the log assertions hold for both.

        Assert.DoesNotContain(capture.Lines, l => l.Contains("System.Net.Http.HttpClient.Otlp", StringComparison.Ordinal));
        Assert.DoesNotContain(Secret, string.Join('|', capture.Lines));
    }

    /// <summary>NB-3: OTEL_EXPORTER_OTLP_HEADERS set in the environment is cleared for a plain-http remote endpoint and kept (as configured) elsewhere.</summary>
    [Fact]
    public void EnvironmentHeaders_NeverReachAnInsecureRemoteEndpoint()
    {
        var previous = Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_HEADERS");
        Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_HEADERS", "api-key=" + Secret);
        try
        {
            var settings = new ObservabilityOptions.OtlpSettings { Headers = null };
            var insecure = new OtlpExporterOptions();
            Assert.Contains(Secret, insecure.Headers ?? string.Empty); // the SDK really read the variable
            PlatformTelemetryServiceCollectionExtensions.ConfigureExporter(insecure, settings, new Uri("http://collector.example.invalid:4318"), "/v1/traces");
            Assert.Null(insecure.Headers);

            var loopback = new OtlpExporterOptions();
            PlatformTelemetryServiceCollectionExtensions.ConfigureExporter(loopback, settings, new Uri("http://127.0.0.1:4318"), "/v1/traces");
            Assert.Null(loopback.Headers); // configured value wins over the environment: none configured means none sent
        }
        finally
        {
            Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_HEADERS", previous);
        }
    }

    /// <summary>NB-8a: an "exception" span event (message and stack are free text) is removed before export; other events stay.</summary>
    [Fact]
    public void ExceptionSpanEvents_AreDroppedBeforeExport_OtherEventsKept()
    {
        using var harness = TelemetryHarness.Create(new Dictionary<string, string?> { ["Observability:GeneralTraceExporter"] = "Null", ["Observability:LlmSpanExporter"] = "Null" });
        using (var span = PlatformTelemetry.Source.StartActivity("exception-probe"))
        {
            Assert.NotNull(span);
            span!.AddEvent(new ActivityEvent("progress"));
            span.AddEvent(new ActivityEvent("exception", tags: new ActivityTagsCollection { ["exception.message"] = Secret, ["exception.stacktrace"] = "at Secret " + Secret }));
            span.AddEvent(new ActivityEvent("done"));
        }

        var exported = Assert.Single(harness.ExportedSpans(), s => s.OperationName == "exception-probe");
        Assert.DoesNotContain(exported.Events, e => e.Name == "exception");
        Assert.Equal(new[] { "progress", "done" }, exported.Events.Select(e => e.Name).ToArray());
        Assert.DoesNotContain(Secret, string.Join('|', exported.Events.SelectMany(e => e.Tags.Select(t => t.Value?.ToString()))));
    }
}
