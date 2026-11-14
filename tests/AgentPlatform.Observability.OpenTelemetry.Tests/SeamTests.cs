// File: SeamTests.cs
// Proves the vendor-neutral seam (owner decision, 2026-11-14): an ALTERNATIVE telemetry adapter - here a fake that registers only a plain
// System.Diagnostics ActivityListener and MeterListener plus a record exporter, with NO OpenTelemetry package involved in the wiring -
// receives the LLM span, the run and node spans and the metrics through the unchanged components (the real emitter, the real Gateway
// publisher adapter, the real run span tracker's inputs). Nothing in the components changes to switch adapters; only which one the host
// registers. The OpenTelemetry adapter is deliberately NOT registered in these tests.

using System.Diagnostics;
using System.Diagnostics.Metrics;
using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.Observability.Infrastructure.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.Observability.OpenTelemetry.Tests;

/// <summary>A stand-in for "some other SDK or vendor adapter", built from BCL types only.</summary>
public sealed class FakeTelemetryAdapter : IDisposable
{
    private readonly ActivityListener _spans;
    private readonly MeterListener _meters = new();

    /// <summary>Names of the activities the fake adapter saw stop.</summary>
    public List<string> Spans { get; } = new();

    /// <summary>Tags of every finished activity, by activity name.</summary>
    public Dictionary<string, List<KeyValuePair<string, object?>>> SpanTags { get; } = new();

    /// <summary>Names of the metric instruments that produced a measurement.</summary>
    public HashSet<string> Metrics { get; } = new();

    /// <summary>The record exporter the fake registers in place of OTLP.</summary>
    public RecordingExporter Exporter { get; } = new();

    /// <summary>Subscribes to the platform source and meter by name, exactly what the OpenTelemetry adapter does.</summary>
    public FakeTelemetryAdapter()
    {
        _spans = new ActivityListener
        {
            ShouldListenTo = source => source.Name == TelemetryNames.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (Spans)
                {
                    Spans.Add(activity.OperationName);
                    SpanTags[activity.OperationName] = activity.TagObjects.ToList();
                }
            },
        };
        ActivitySource.AddActivityListener(_spans);
        _meters.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == TelemetryNames.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _meters.SetMeasurementEventCallback<long>((i, _, _, _) => Metrics.Add(i.Name));
        _meters.SetMeasurementEventCallback<double>((i, _, _, _) => Metrics.Add(i.Name));
        _meters.Start();
    }

    /// <summary>Registers this adapter's exporter in the container (the alternative to the OTLP adapter's wiring).</summary>
    /// <param name="services">The service collection.</param>
    public void Register(IServiceCollection services) => services.AddKeyedSingleton<ITelemetryExporter>("llm", Exporter);

    /// <summary>Removes the listeners.</summary>
    public void Dispose()
    {
        _spans.Dispose();
        _meters.Dispose();
    }
}

/// <summary>Seam tests.</summary>
public sealed class SeamTests
{
    /// <summary>A fake adapter receives the LLM span, the node span and the metrics with no component changed and no OpenTelemetry registered.</summary>
    [Fact]
    public async Task AlternativeAdapter_ReceivesTelemetry_WithoutComponentChanges()
    {
        using var fake = new FakeTelemetryAdapter();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Observability:GeneralTraceExporter"] = "Null",
            ["Observability:LlmSpanExporter"] = "Null",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddObservability(configuration);   // the library seams: the same call every host makes
        fake.Register(services);                     // the alternative adapter, instead of AddPlatformTelemetry
        await using var provider = services.BuildServiceProvider();

        // A node span as the Runner's tracker would start it (BCL only), with the LLM call inside it through the real publisher.
        using (PlatformTelemetry.Source.StartActivity(TelemetryNames.NodeActivity))
        {
            var publisher = new ObservabilityLlmCallTelemetryPublisherAdapter(provider.GetRequiredService<ILlmSpanEmitter>());
            publisher.Publish(
                new LlmRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "default", new[] { new LlmMessage("user", "hi") }, ProjectId: Guid.NewGuid(), UserId: Guid.NewGuid()),
                new LlmResponse("openai", "gpt-test", "ok", 5, 6, TimeSpan.FromMilliseconds(20), 0.001m, BudgetStatus.Ok));
        }

        PlatformTelemetry.RecordRun("succeeded", TimeSpan.FromSeconds(2));
        await Task.Delay(200);

        Assert.Contains("chat gpt-test", fake.Spans);
        Assert.Contains(TelemetryNames.NodeActivity, fake.Spans);
        Assert.Contains(fake.SpanTags["chat gpt-test"], t => t.Key == TelemetryAttributeNames.GenAiRequestModel && (string?)t.Value == "gpt-test");
        Assert.Contains(TelemetryNames.MetricLlmTokens, fake.Metrics);
        Assert.Contains(TelemetryNames.MetricRunCount, fake.Metrics);
        Assert.Single(fake.Exporter.Records);
    }
}
