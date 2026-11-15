// File: NLogTelemetryLeakTests.cs
// build-opentelemetry review item QA-3 (security control T6) for the Platform API, through the REAL NLog path: the host boots with its own
// UseNLog() and its own nlog.config (no substitute provider, no SetMinimumLevel). An NLog MemoryTarget is attached to that configuration's
// rules after boot, so it records what the console and file targets would write. Three variants: the shipped rules; every rule lowered to
// Trace (operator troubleshooting); and Trace with the config's HttpClient suppression rule removed, which is the positive canary showing
// the capture does see HttpClient Trace lines (an arbitrary client's, with header values redacted) while the OTLP exporter's lines are
// absent because the adapter removed their logging handlers. In every variant the OTLP header sentinel is in no log line, span, metric
// or SDK diagnostic event (SentinelCapture keeps the span, metric and EventSource side).

using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>Real-NLog leak tests for the Platform API.</summary>
[Collection(PlatformHostCollection.Name)]
public sealed class NLogTelemetryLeakTests
{
    private const string Sentinel = "SENTINEL-OTLP-123";

    /// <summary>
    /// The OTLP header value never reaches an NLog target, in the shipped configuration, at Trace for every logger, and at Trace without the
    /// config-level suppression rule; the last variant also proves HttpClient Trace lines are visible (redacted) for a non-exporter client.
    /// </summary>
    /// <param name="lowerToTrace">Lower every writing rule to Trace.</param>
    /// <param name="removeHttpClientRule">Remove the nlog.config HttpClient suppression rule.</param>
    /// <remarks>
    /// Steps:
    /// 1. Boot the real host with an OTLP endpoint and the sentinel header (its own UseNLog and nlog.config apply).
    /// 2. Attach the NLog memory target and apply the variant.
    /// 3. Use the host (health, an API call), call the canary client, flush the exporters so they really send.
    /// 4. Assert: the sentinel is nowhere; the canary value is nowhere; no exporter HttpClient line; and in the no-rule variant the canary
    ///    client's header line exists with the value redacted.
    /// </remarks>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PlatformApi_RealNLog_OtlpHeaderNeverReachesATarget(bool lowerToTrace, bool removeHttpClientRule)
    {
        using var sentinels = new SentinelCapture();
        using var factory = new PlatformHostFactory(backgroundServices: false);
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Observability:Exporter"] = "Otlp",
            ["Observability:Otlp:Endpoint"] = "http://127.0.0.1:8698",
            ["Observability:Otlp:Protocol"] = "http/protobuf",
            ["Observability:Otlp:Headers"] = "api_key=" + Sentinel,
            ["Observability:Otlp:SamplingRatio"] = "1",
            ["Observability:GeneralTraceExporter"] = "Null",
            ["Observability:LlmSpanExporter"] = "Null",
        })));
        using var client = host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);

        using var nlog = new NLogMemoryCapture(lowerToTrace, removeHttpClientRule);
        await client.GetAsync("/api/v1/telemetry-secret-probe");
        await NLogMemoryCapture.ExerciseCanaryClientAsync(host.Services);
        host.Services.GetRequiredService<TracerProvider>().ForceFlush(3000);
        host.Services.GetRequiredService<MeterProvider>().ForceFlush(3000);
        await Task.Delay(500);

        var lines = nlog.Lines();
        var text = string.Join('\n', lines);
        Assert.NotEmpty(lines); // the memory target is really attached to the real rules
        Assert.DoesNotContain(Sentinel, text);
        Assert.DoesNotContain(Sentinel, sentinels.AllText());
        Assert.DoesNotContain(NLogMemoryCapture.CanaryHeaderValue, text);
        Assert.DoesNotContain(lines, l => l.Contains("HttpClient.Otlp", StringComparison.Ordinal));
        if (removeHttpClientRule)
        {
            Assert.Contains(lines, l => l.Contains("HttpClient.nlog-canary-client", StringComparison.Ordinal) && l.Contains("X-Vault-Token", StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            Assert.DoesNotContain(lines, l => (l.StartsWith("TRACE|", StringComparison.Ordinal) || l.StartsWith("DEBUG|", StringComparison.Ordinal) || l.StartsWith("INFO|", StringComparison.Ordinal)) && l.Contains("System.Net.Http.HttpClient", StringComparison.Ordinal)); // Information lines carry full outbound URLs: nothing below Warning
        }
    }
}
