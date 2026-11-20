// File: WorkerTelemetryBootTests.cs
// build-opentelemetry: the Agent Runner Worker host composes and builds with no OTLP endpoint configured, whether the exporter is unset,
// Null, File, or Otlp without an endpoint, and the SDK providers behind its one AddPlatformTelemetry call exist. The composition is the
// Worker's own Program.cs sequence (generic host builder, AddPlatformTelemetry, AddPlatformAuditing, AddAgentRunnerInfrastructureCore,
// AddAgentRunnerWorkerHost, AddRunnerAuditing; the audit port is required since build-platform-audit PA-F15); the host is built but not started, so no task hub work is claimed. (The replay tests additionally start the
// real Worker executable with no Observability settings at all, which proves the process itself boots.)

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.Observability.OpenTelemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

/// <summary>Host composition tests for the telemetry registration.</summary>
public sealed class WorkerTelemetryBootTests
{
    /// <summary>The Worker host builds and its tracer and meter providers exist for each no-endpoint configuration.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("Null")]
    [InlineData("File")]
    [InlineData("Otlp")]
    public void WorkerHost_Builds_WithNoOtlpEndpoint(string? exporter)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddConfiguration(AgentRunnerTestHostFactory.BuildConfiguration($"workerboot-{Guid.NewGuid():N}", "http://localhost:1", "http://localhost:1"));
        if (exporter is not null)
        {
            builder.Configuration["Observability:Exporter"] = exporter;
        }

        builder.Services.AddPlatformTelemetry(builder.Configuration);
        builder.Services.AddPlatformAuditing(builder.Configuration, "AgentRunner", "agent-runner-worker");
        builder.Services.AddAgentRunnerInfrastructureCore(builder.Configuration);
        builder.Services.AddAgentRunnerWorkerHost();
        builder.Services.AddRunnerAuditing();

        using var host = builder.Build();

        Assert.NotNull(host.Services.GetRequiredService<TracerProvider>());
        Assert.NotNull(host.Services.GetRequiredService<MeterProvider>());
    }

    /// <summary>
    /// T6: the Worker host composed with an OTLP endpoint and a header value, started (so the telemetry startup diagnostics run) and flushed,
    /// writes that value to no log line, span, metric or SDK diagnostic event.
    /// </summary>
    [Fact]
    public async Task WorkerHost_OtlpHeaderValue_NeverAppearsInLogsSpansOrMetrics()
    {
        const string sentinel = "SENTINEL-OTLP-123";
        using var capture = new SentinelCapture();
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddConfiguration(AgentRunnerTestHostFactory.BuildConfiguration($"workerboot-{Guid.NewGuid():N}", "http://localhost:1", "http://localhost:1"));
        builder.Configuration["Observability:Exporter"] = "Otlp";
        builder.Configuration["Observability:Otlp:Endpoint"] = "http://127.0.0.1:8696";
        builder.Configuration["Observability:Otlp:Protocol"] = "http/protobuf";
        builder.Configuration["Observability:Otlp:Headers"] = "api_key=" + sentinel;
        builder.Configuration["Observability:CaptureContent"] = "true";
        capture.Attach(builder.Services);
        builder.Services.AddPlatformTelemetry(builder.Configuration);
        builder.Services.AddPlatformAuditing(builder.Configuration, "AgentRunner", "agent-runner-worker");
        builder.Services.AddAgentRunnerInfrastructureCore(builder.Configuration);
        builder.Services.AddAgentRunnerWorkerHost();
        builder.Services.AddRunnerAuditing();

        using var host = builder.Build();
        // Start only the telemetry diagnostics: the real task hub worker is not started (no task hub work is claimed).
        foreach (var service in host.Services.GetServices<IHostedService>().Where(s => s.GetType().Name == "TelemetryStartupDiagnostics"))
        {
            await service.StartAsync(CancellationToken.None);
        }

        host.Services.GetRequiredService<TracerProvider>().ForceFlush(3000);
        host.Services.GetRequiredService<MeterProvider>().ForceFlush(3000);

        Assert.True(capture.LogCount() > 0, "the capture must have seen the startup warning");
        Assert.DoesNotContain(sentinel, capture.AllText());
    }
}
