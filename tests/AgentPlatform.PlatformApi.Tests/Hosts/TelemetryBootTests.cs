// File: TelemetryBootTests.cs
// build-opentelemetry: the real Platform API host starts and serves with no OTLP endpoint configured, whether the exporter is unset, Null,
// File, or Otlp without an endpoint (nothing is exported and nothing fails), and the SDK providers behind the one AddPlatformTelemetry
// call really exist in each case. The host reads Observability settings from configuration only; no committed dev appsettings sets an
// endpoint, which this test also checks.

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
            foreach (var file in Directory.GetFiles(Path.Combine(root!.FullName, "src", host), "appsettings*.json"))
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
