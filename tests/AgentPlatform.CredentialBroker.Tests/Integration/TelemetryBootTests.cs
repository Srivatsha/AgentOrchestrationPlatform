// File: TelemetryBootTests.cs
// build-opentelemetry: the real Credential Broker host starts with no OTLP endpoint configured, whether the exporter is unset, Null, File,
// or Otlp without an endpoint, and the SDK providers behind its one AddPlatformTelemetry call exist. The host runs in memory against the
// test database named by AGENTPLATFORM_TEST_DATABASE; nothing is exported anywhere.

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

namespace AgentPlatform.CredentialBroker.Tests.Integration;

/// <summary>Host boot tests for the telemetry registration.</summary>
public sealed class TelemetryBootTests
{
    /// <summary>The Credential Broker host starts and builds both SDK providers for each no-endpoint configuration.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("Null")]
    [InlineData("File")]
    [InlineData("Otlp")]
    public async Task CredentialBroker_Starts_WithNoOtlpEndpoint(string? exporter)
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:CredentialBrokerDatabase", TestDatabase.ConnectionString());
            if (exporter is not null)
            {
                builder.UseSetting("Observability:Exporter", exporter);
            }
        });

        Assert.NotNull(factory.Services.GetRequiredService<TracerProvider>());
        Assert.NotNull(factory.Services.GetRequiredService<MeterProvider>());
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/not-a-route");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }
}
