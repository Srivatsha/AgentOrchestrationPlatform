// File: TelemetryBootTests.cs
// build-opentelemetry: the real Credential Broker host starts with no OTLP endpoint configured, whether the exporter is unset, Null, File,
// or Otlp without an endpoint, and the SDK providers behind its one AddPlatformTelemetry call exist. The host runs in memory against the
// test database named by AGENTPLATFORM_TEST_DATABASE; nothing is exported anywhere.

using System.Diagnostics;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using AgentPlatform.CredentialBroker.Tests.TestSupport;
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
            ServiceTokens.Configure(builder);
            if (exporter is not null)
            {
                builder.UseSetting("Observability:Exporter", exporter);
            }
        });

        Assert.NotNull(factory.Services.GetRequiredService<TracerProvider>());
        Assert.NotNull(factory.Services.GetRequiredService<MeterProvider>());
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/not-a-route");

        // build-connector-credentials: the Broker now denies by default, so a request for a route that does not exist is refused as unauthenticated (401)
        // before routing can say 404: an unauthenticated caller learns nothing about which routes exist.
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>T6: the Credential Broker booted with an OTLP endpoint and a header value, then used, writes that value to no log, span, metric or SDK event.</summary>
    [Fact]
    public async Task CredentialBroker_OtlpHeaderValue_NeverAppearsInLogsSpansOrMetrics()
    {
        const string sentinel = "SENTINEL-OTLP-123";
        using var capture = new SentinelCapture();
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Observability:Exporter", "Otlp");
            builder.UseSetting("Observability:Otlp:Endpoint", "http://127.0.0.1:8697");
            builder.UseSetting("Observability:Otlp:Protocol", "http/protobuf");
            builder.UseSetting("Observability:Otlp:Headers", "api_key=" + sentinel);
            builder.ConfigureServices(capture.Attach);
        });

        using var client = factory.CreateClient();
        await client.GetAsync("/not-a-route");
        factory.Services.GetRequiredService<TracerProvider>().ForceFlush(3000);
        factory.Services.GetRequiredService<MeterProvider>().ForceFlush(3000);
        await Task.Delay(300);

        Assert.True(capture.LogCount() > 0, "the capture must have seen log output");
        Assert.DoesNotContain(sentinel, capture.AllText());
    }

    /// <summary>T3: the Credential Broker is the one other place that honours an incoming parent (the Runner calls it), so its server span joins the supplied trace.</summary>
    [Fact]
    public async Task CredentialBroker_ContinuesTheCallersTraceParent()
    {
        const string traceId = "2af7651916cd43dd8448eb211c80319c";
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

        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(ServiceTokens.Configure);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/not-a-route");
        request.Headers.TryAddWithoutValidation("traceparent", $"00-{traceId}-d7ad6b7169203331-01");
        await client.SendAsync(request);
        await Task.Delay(300);

        lock (stopped)
        {
            Assert.Contains(stopped, a => a.Kind == ActivityKind.Server && a.TraceId.ToString() == traceId);
        }
    }
}
