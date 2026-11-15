// File: TelemetryHarness.cs
// Test support: builds a DI container the way a host does (AddObservability for the seams, AddPlatformTelemetry for the OpenTelemetry
// adapter) plus OpenTelemetry's in-memory exporter for spans, and a raw BCL MeterListener that records every metric measurement with
// its tags. Nothing here talks to a network.

using System.Diagnostics;
using System.Diagnostics.Metrics;
using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.Observability.Infrastructure.DependencyInjection;
using AgentPlatform.Observability.OpenTelemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace AgentPlatform.Observability.OpenTelemetry.Tests;

/// <summary>One recorded metric measurement: instrument name, value, and its tags.</summary>
/// <param name="Instrument">The instrument name.</param>
/// <param name="Value">The measured value.</param>
/// <param name="Tags">The tags the measurement carried.</param>
public sealed record MetricSample(string Instrument, double Value, IReadOnlyDictionary<string, object?> Tags);

/// <summary>A running telemetry stack for one test.</summary>
public sealed class TelemetryHarness : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly List<MetricSample> _samples = new();

    private readonly List<Activity> _spans;

    /// <summary>The service provider holding the seams and the SDK providers.</summary>
    public ServiceProvider Provider { get; }

    /// <summary>The metric measurements seen on the platform meter.</summary>
    public IReadOnlyList<MetricSample> Samples
    {
        get
        {
            lock (_samples)
            {
                return _samples.ToList();
            }
        }
    }

    /// <summary>Wraps the built provider and span list, and starts listening to the platform meter.</summary>
    private TelemetryHarness(ServiceProvider provider, List<Activity> spans)
    {
        Provider = provider;
        _spans = spans;
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == TelemetryNames.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((i, v, tags, _) => Record(i, v, tags));
        _listener.SetMeasurementEventCallback<double>((i, v, tags, _) => Record(i, v, tags));
        _listener.Start();
    }

    /// <summary>
    /// Builds the stack.
    /// </summary>
    /// <param name="settings">Configuration key/values (for example Observability:Exporter).</param>
    /// <param name="configureServices">Extra registrations, run before the provider is built.</param>
    /// <returns>The harness; dispose it to tear everything down.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Build configuration from the settings.
    /// 2. Register logging, the Observability seams (AddObservability) and the adapter (AddPlatformTelemetry).
    /// 3. Add the in-memory span exporter to the same tracer provider.
    /// 4. Build, and resolve the tracer provider so the SDK starts listening.
    /// </remarks>
    public static TelemetryHarness Create(IDictionary<string, string?>? settings = null, Action<IServiceCollection>? configureServices = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? new Dictionary<string, string?>()).Build();
        var spans = new List<Activity>();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddObservability(configuration);
        services.AddPlatformTelemetry(configuration);
        services.AddOpenTelemetry().WithTracing(t => t.AddInMemoryExporter(spans));
        configureServices?.Invoke(services);
        var provider = services.BuildServiceProvider();
        _ = provider.GetRequiredService<TracerProvider>();
        return new TelemetryHarness(provider, spans);
    }

    /// <summary>The spans the OpenTelemetry pipeline exported so far (flushes the pipeline first).</summary>
    public IReadOnlyList<Activity> ExportedSpans()
    {
        Provider.GetRequiredService<TracerProvider>().ForceFlush(5000);
        lock (_spans)
        {
            return _spans.ToList();
        }
    }

    /// <summary>Stores one metric measurement with a copy of its tags under a lock.</summary>
    private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var copy = new Dictionary<string, object?>();
        foreach (var tag in tags)
        {
            copy[tag.Key] = tag.Value;
        }

        lock (_samples)
        {
            _samples.Add(new MetricSample(instrument.Name, value, copy));
        }
    }

    /// <summary>Disposes the listener and the provider.</summary>
    public void Dispose()
    {
        _listener.Dispose();
        Provider.Dispose();
    }
}
