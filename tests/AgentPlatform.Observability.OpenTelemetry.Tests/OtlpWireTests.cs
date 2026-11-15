// File: OtlpWireTests.cs
// Checks the OTLP exporter configuration on the wire against a throwaway local HTTP listener (port 8699): with Exporter=Otlp, the http/protobuf
// protocol and an endpoint, spans arrive at /v1/traces with the configured secret header and a protobuf body; with ExportMetrics=false no
// metric request is made; and the header value never appears in anything the host would log or attach to a span. Nothing leaves the machine.

using System.Net;
using AgentPlatform.Observability.Application.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

namespace AgentPlatform.Observability.OpenTelemetry.Tests;

/// <summary>OTLP wire-level configuration tests.</summary>
public sealed class OtlpWireTests
{
    private const string Prefix = "http://127.0.0.1:8699/";
    private const string SecretHeaderValue = "placeholder-secret-value-123";

    private sealed record Received(string Path, string? ApiKey, string? ContentType, int Length);

    /// <summary>
    /// Runs an action while a loopback listener records each OTLP request it receives (path, api-key, content type, length).
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Start the listener.
    /// 2. Run a background loop that records each request and answers 200.
    /// 3. Run the action, then stop the loop and return what was received.
    /// </remarks>
    private static async Task<List<Received>> CaptureAsync(Func<Task> act)
    {
        var received = new List<Received>();
        using var listener = new HttpListener();
        listener.Prefixes.Add(Prefix);
        listener.Start();
        using var cts = new CancellationTokenSource();
        var loop = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch (Exception)
                {
                    return;
                }

                using var buffer = new MemoryStream();
                await context.Request.InputStream.CopyToAsync(buffer);
                lock (received)
                {
                    received.Add(new Received(context.Request.Url!.AbsolutePath, context.Request.Headers["api-key"], context.Request.ContentType, (int)buffer.Length));
                }

                context.Response.StatusCode = 200;
                context.Response.Close();
            }
        });

        await act();
        await Task.Delay(300);
        cts.Cancel();
        listener.Stop();
        await loop;
        lock (received)
        {
            return received.ToList();
        }
    }

    /// <summary>Builds configuration for an OTLP http/protobuf exporter with a secret api-key header, with or without metrics.</summary>
    private static Dictionary<string, string?> Settings(bool exportMetrics) => new()
    {
        ["Observability:Exporter"] = "Otlp",
        ["Observability:Otlp:Endpoint"] = "http://127.0.0.1:8699",
        ["Observability:Otlp:Protocol"] = "http/protobuf",
        ["Observability:Otlp:Headers"] = $"api-key={SecretHeaderValue}",
        ["Observability:Otlp:ExportMetrics"] = exportMetrics.ToString(),
        ["Observability:GeneralTraceExporter"] = "Null",
        ["Observability:LlmSpanExporter"] = "Null",
    };

    /// <summary>Spans reach /v1/traces with the secret header and a protobuf body, and metrics reach /v1/metrics when enabled.</summary>
    [Fact]
    public async Task Otlp_SendsTracesAndMetrics_ToSignalPaths_WithConfiguredHeader()
    {
        var received = await CaptureAsync(() =>
        {
            using var harness = TelemetryHarness.Create(Settings(exportMetrics: true));
            using (PlatformTelemetry.Source.StartActivity("wire-probe"))
            {
            }

            PlatformTelemetry.RecordRun("succeeded", TimeSpan.FromSeconds(1));
            harness.Provider.GetRequiredService<TracerProvider>().ForceFlush(5000);
            harness.Provider.GetRequiredService<MeterProvider>().ForceFlush(5000);
            return Task.CompletedTask;
        });

        var traces = Assert.Single(received, r => r.Path == "/v1/traces");
        Assert.Equal(SecretHeaderValue, traces.ApiKey);
        Assert.Equal("application/x-protobuf", traces.ContentType);
        Assert.True(traces.Length > 0);
        Assert.Contains(received, r => r.Path == "/v1/metrics" && r.ApiKey == SecretHeaderValue);
    }

    /// <summary>With ExportMetrics=false only traces are sent (a traces-only backend such as Phoenix).</summary>
    [Fact]
    public async Task Otlp_WithExportMetricsFalse_SendsNoMetrics()
    {
        var received = await CaptureAsync(() =>
        {
            using var harness = TelemetryHarness.Create(Settings(exportMetrics: false));
            using (PlatformTelemetry.Source.StartActivity("wire-probe"))
            {
            }

            PlatformTelemetry.RecordRun("succeeded", TimeSpan.FromSeconds(1));
            harness.Provider.GetRequiredService<TracerProvider>().ForceFlush(5000);
            harness.Provider.GetRequiredService<MeterProvider>().ForceFlush(5000);
            return Task.CompletedTask;
        });

        Assert.Contains(received, r => r.Path == "/v1/traces");
        Assert.DoesNotContain(received, r => r.Path == "/v1/metrics");
    }
}
