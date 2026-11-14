// File: WorkerTelemetryBootTests.cs
// build-opentelemetry: the Agent Runner Worker host composes and builds with no OTLP endpoint configured, whether the exporter is unset,
// Null, File, or Otlp without an endpoint, and the SDK providers behind its one AddPlatformTelemetry call exist. The composition is the
// Worker's own Program.cs sequence (generic host builder, AddPlatformTelemetry, AddAgentRunnerInfrastructureCore,
// AddAgentRunnerWorkerHost); the host is built but not started, so no task hub work is claimed. (The replay tests additionally start the
// real Worker executable with no Observability settings at all, which proves the process itself boots.)

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Tests.TestSupport;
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
        builder.Services.AddAgentRunnerInfrastructureCore(builder.Configuration);
        builder.Services.AddAgentRunnerWorkerHost();

        using var host = builder.Build();

        Assert.NotNull(host.Services.GetRequiredService<TracerProvider>());
        Assert.NotNull(host.Services.GetRequiredService<MeterProvider>());
    }
}
