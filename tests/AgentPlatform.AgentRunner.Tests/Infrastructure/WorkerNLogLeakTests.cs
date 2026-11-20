// File: WorkerNLogLeakTests.cs
// build-opentelemetry review item QA-3 (security control T6) for the Agent Runner Worker, through the REAL NLog path: the host is composed with
// the Worker's own Program.cs logging sequence (ClearProviders, AddNLog) over the Worker's own nlog.config, with no substitute provider and no
// SetMinimumLevel. An NLog MemoryTarget is attached to that configuration's rules after boot. Variants: shipped rules; every rule lowered to
// Trace; and Trace with the HttpClient suppression rule removed (the positive canary: an arbitrary client's HttpClient Trace lines are
// captured with header values redacted, the OTLP exporter's are absent). The OTLP header sentinel must be in no target output, span, metric
// or SDK diagnostic event.

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.Observability.OpenTelemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NLog;
using NLog.Config;
using NLog.Extensions.Logging;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

/// <summary>Real-NLog leak tests for the Worker host.</summary>
[Collection("WorkerNLog")]
public sealed class WorkerNLogLeakTests
{
    private const string Sentinel = "SENTINEL-OTLP-123";

    /// <summary>Finds the Worker's own nlog.config in the source tree.</summary>
    /// <returns>The absolute path.</returns>
    private static string WorkerNLogConfigPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "AgentRunner", "AgentPlatform.AgentRunner.Worker", "nlog.config");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("The Worker's nlog.config was not found above " + AppContext.BaseDirectory);
    }

    /// <summary>The OTLP header value never reaches an NLog target, in each of the three variants.</summary>
    /// <param name="lowerToTrace">Lower every writing rule to Trace.</param>
    /// <param name="removeHttpClientRule">Remove the nlog.config HttpClient suppression rule.</param>
    /// <remarks>
    /// Steps:
    /// 1. Load the Worker's real nlog.config as NLog's configuration and compose the host as Program.cs does (ClearProviders, AddNLog).
    /// 2. Build it with an OTLP endpoint and the sentinel header, start the telemetry diagnostics, attach the memory target and apply the variant.
    /// 3. Emit a span and a metric, call the canary client, flush so the exporters really send.
    /// 4. Assert the sentinel and canary value are in no line, there is no exporter HttpClient line, and in the no-rule variant the canary
    ///    client's header line is present with its value redacted.
    /// </remarks>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task WorkerHost_RealNLog_OtlpHeaderNeverReachesATarget(bool lowerToTrace, bool removeHttpClientRule)
    {
        using var sentinels = new SentinelCapture();
        LogManager.Configuration = new XmlLoggingConfiguration(WorkerNLogConfigPath());
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddNLog();
        builder.Configuration.AddConfiguration(AgentRunnerTestHostFactory.BuildConfiguration($"workernlog-{Guid.NewGuid():N}", "http://localhost:1", "http://localhost:1"));
        builder.Configuration["Observability:Exporter"] = "Otlp";
        builder.Configuration["Observability:Otlp:Endpoint"] = "http://127.0.0.1:8697";
        builder.Configuration["Observability:Otlp:Protocol"] = "http/protobuf";
        builder.Configuration["Observability:Otlp:Headers"] = "api_key=" + Sentinel;
        builder.Configuration["Observability:Otlp:SamplingRatio"] = "1";
        builder.Configuration["Observability:CaptureContent"] = "true";
        builder.Services.AddPlatformTelemetry(builder.Configuration);
        builder.Services.AddPlatformAuditing(builder.Configuration, "AgentRunner", "agent-runner-worker");
        builder.Services.AddAgentRunnerInfrastructureCore(builder.Configuration);
        builder.Services.AddAgentRunnerWorkerHost();
        builder.Services.AddRunnerAuditing();

        using var host = builder.Build();
        using var nlog = new NLogMemoryCapture(lowerToTrace, removeHttpClientRule);
        foreach (var service in host.Services.GetServices<IHostedService>().Where(s => s.GetType().Name == "TelemetryStartupDiagnostics"))
        {
            await service.StartAsync(CancellationToken.None);
        }

        using (var span = PlatformTelemetry.Source.StartActivity("worker-nlog-canary"))
        {
            Assert.NotNull(span);
        }

        PlatformTelemetry.RecordRun("succeeded", TimeSpan.FromSeconds(1));
        await NLogMemoryCapture.ExerciseCanaryClientAsync(host.Services);
        host.Services.GetRequiredService<TracerProvider>().ForceFlush(3000);
        host.Services.GetRequiredService<MeterProvider>().ForceFlush(3000);
        await Task.Delay(500);

        var lines = nlog.Lines();
        var text = string.Join('\n', lines);
        Assert.NotEmpty(lines); // the startup diagnostics warning went through the real rules into the memory target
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
