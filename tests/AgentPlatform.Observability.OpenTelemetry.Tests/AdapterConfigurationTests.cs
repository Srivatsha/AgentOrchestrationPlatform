// File: AdapterConfigurationTests.cs
// Tests of how Observability:Exporter and Observability:Otlp choose what the adapter registers: nothing exported and nothing failing
// without an endpoint (or with Null or File), an OTLP exporter only for Otlp with a valid endpoint, the legacy per-group File/Null keys
// still working, and the sampler keeping error spans at any ratio.

using System.Diagnostics;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.Observability.Infrastructure.DependencyInjection;
using AgentPlatform.Observability.Infrastructure.ExternalServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

namespace AgentPlatform.Observability.OpenTelemetry.Tests;

/// <summary>Configuration behaviour of the adapter and of the record exporter selection.</summary>
public sealed class AdapterConfigurationTests
{
    /// <summary>Builds options with the given exporter name and OTLP endpoint.</summary>
    private static ObservabilityOptions Options(string? exporter, string? endpoint) => new()
    {
        Exporter = exporter,
        Otlp = { Endpoint = endpoint },
    };

    /// <summary>Only Otlp with a valid absolute endpoint registers an OTLP exporter.</summary>
    [Theory]
    [InlineData(null, null, false)]
    [InlineData(null, "http://localhost:4317", false)]
    [InlineData("Null", "http://localhost:4317", false)]
    [InlineData("File", "http://localhost:4317", false)]
    [InlineData("Otlp", null, false)]
    [InlineData("Otlp", "", false)]
    [InlineData("Otlp", "not a uri", false)]
    [InlineData("Otlp", "http://localhost:4317", true)]
    [InlineData("otlp", "https://collector.example.invalid:4318", true)]
    public void OtlpExporter_IsRegisteredOnlyWithOtlpAndAValidEndpoint(string? exporter, string? endpoint, bool expected)
    {
        Assert.Equal(expected, PlatformTelemetryServiceCollectionExtensions.ShouldExportOtlp(Options(exporter, endpoint), out var parsed));
        Assert.Equal(expected, parsed is not null);
    }

    /// <summary>With no configuration at all the providers still build and spans and metrics flow without error.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("Null")]
    [InlineData("File")]
    [InlineData("Otlp")]
    public void HostServices_BuildAndRun_WithNoEndpoint(string? exporter)
    {
        var settings = new Dictionary<string, string?> { ["Observability:GeneralTraceExporter"] = "Null", ["Observability:LlmSpanExporter"] = "Null" };
        if (exporter is not null)
        {
            settings["Observability:Exporter"] = exporter;
        }

        using var harness = TelemetryHarness.Create(settings);
        _ = harness.Provider.GetRequiredService<MeterProvider>();
        using (var span = PlatformTelemetry.Source.StartActivity("probe"))
        {
            Assert.NotNull(span);
        }

        PlatformTelemetry.RecordRun("succeeded", TimeSpan.FromSeconds(1));
        Assert.Contains(harness.ExportedSpans(), s => s.OperationName == "probe");
    }

    /// <summary>An unknown Exporter value is refused at start, so a typo never silently exports nothing.</summary>
    [Fact]
    public void UnknownExporter_IsRefused()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Observability:Exporter"] = "Splunk" }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddObservability(configuration);
        using var provider = services.BuildServiceProvider();
        Assert.Throws<NotSupportedException>(() => provider.GetRequiredKeyedService<ITelemetryExporter>("general"));
    }

    /// <summary>Exporter File selects File for both record groups and Otlp selects Null (the activity pipeline carries them); unset keeps the legacy keys.</summary>
    [Theory]
    [InlineData(null, "File", "File")]
    [InlineData(null, "Null", "Null")]
    [InlineData("File", "Null", "File")]
    [InlineData("Null", "File", "Null")]
    [InlineData("Otlp", "File", "Null")]
    public void RecordExporterKind_ReconcilesLegacyKeysWithExporter(string? exporter, string legacy, string expected)
    {
        var options = new ObservabilityOptions { Exporter = exporter };
        Assert.Equal(expected, ObservabilityServiceCollectionExtensions.EffectiveKind(options, legacy));
    }

    /// <summary>The DTF polling stored procedures are filtered out of SQL spans; application commands are kept.</summary>
    [Fact]
    public void SqlFilter_DropsDurableTaskPolling_KeepsApplicationQueries()
    {
        using var poll = new Microsoft.Data.SqlClient.SqlCommand("dt._LockNextTaskOrchestration");
        using var query = new Microsoft.Data.SqlClient.SqlCommand("SELECT 1");
        Assert.False(PlatformTelemetryServiceCollectionExtensions.IsNotDurableTaskPolling(poll));
        Assert.True(PlatformTelemetryServiceCollectionExtensions.IsNotDurableTaskPolling(query));
        Assert.True(PlatformTelemetryServiceCollectionExtensions.IsNotDurableTaskPolling(new object()));
    }

    /// <summary>At ratio 0 a healthy root span is not exported, an error span is, and at ratio 1 both are.</summary>
    [Theory]
    [InlineData(0.0, 1)]
    [InlineData(1.0, 2)]
    public void Sampler_AlwaysKeepsErrorSpans_RegardlessOfRatio(double ratio, int expectedExported)
    {
        using var harness = TelemetryHarness.Create(new Dictionary<string, string?>
        {
            ["Observability:Otlp:SamplingRatio"] = ratio.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Observability:GeneralTraceExporter"] = "Null",
            ["Observability:LlmSpanExporter"] = "Null",
        });

        using (var ok = TraceContextCarrier.StartRoot(PlatformTelemetry.Source, "healthy", ActivityKind.Internal, links: null))
        {
            Assert.NotNull(ok);
        }

        using (var bad = TraceContextCarrier.StartRoot(PlatformTelemetry.Source, "broken", ActivityKind.Internal, links: null))
        {
            bad!.SetStatus(ActivityStatusCode.Error, "failed");
        }

        var names = harness.ExportedSpans().Select(s => s.OperationName).ToList();
        Assert.Equal(expectedExported, names.Count);
        Assert.Contains("broken", names);
    }
}
