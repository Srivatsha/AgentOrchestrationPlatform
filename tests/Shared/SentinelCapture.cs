// File: SentinelCapture.cs
// Test support shared by the host boot tests (build-opentelemetry security control T6). It collects, in one place, everything a running host
// could leak a configured secret through: every ILogger message at Trace (with its structured properties; NLog renders exactly these), every
// finished Activity (name, status, tags, events, baggage, links), every metric measurement with its tags, and the text of OpenTelemetry's own
// diagnostic event sources. A test boots a host with a sentinel header value, exercises it, and asserts the sentinel is absent from AllText().
// Link this file into a test project (see the project file) instead of copying it.

using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Diagnostics.Tracing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

/// <summary>Collects logs, spans, metrics and SDK diagnostics for a leak check.</summary>
internal sealed class SentinelCapture : EventListener, ILoggerProvider
{
    private readonly object _gate = new();
    private readonly List<string> _logs = new();
    private readonly List<string> _events = new();
    private readonly List<string> _spans = new();
    private readonly List<string> _metrics = new();
    private readonly ActivityListener _activityListener;
    private readonly MeterListener _meterListener = new();

    /// <summary>Creates the capture and starts listening to every activity source and meter in the process.</summary>
    public SentinelCapture()
    {
        _activityListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                var parts = new List<string> { activity.DisplayName, activity.OperationName, activity.StatusDescription ?? string.Empty };
                parts.AddRange(activity.TagObjects.Select(t => $"{t.Key}={t.Value}"));
                parts.AddRange(activity.Baggage.Select(b => $"{b.Key}={b.Value}"));
                parts.AddRange(activity.Events.SelectMany(e => e.Tags.Select(t => $"{e.Name}.{t.Key}={t.Value}").Append(e.Name)));
                parts.AddRange(activity.Links.SelectMany(l => (l.Tags ?? Array.Empty<KeyValuePair<string, object?>>()).Select(t => $"{t.Key}={t.Value}")));
                lock (_gate)
                {
                    _spans.Add(string.Join('|', parts));
                }
            },
        };
        ActivitySource.AddActivityListener(_activityListener);

        _meterListener.InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument);
        _meterListener.SetMeasurementEventCallback<long>((i, v, tags, _) => Record(i, v, tags));
        _meterListener.SetMeasurementEventCallback<double>((i, v, tags, _) => Record(i, v, tags));
        _meterListener.SetMeasurementEventCallback<int>((i, v, tags, _) => Record(i, v, tags));
        _meterListener.Start();
    }

    /// <summary>Adds this capture as a logger provider to a host's services (the minimum level is Trace).</summary>
    /// <param name="services">The host's service collection.</param>
    public void Attach(IServiceCollection services)
    {
        services.AddLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Trace);
            logging.AddProvider(this);
        });
    }

    /// <summary>Everything captured so far, as one string.</summary>
    /// <returns>Logs, spans, metrics and SDK diagnostic events joined by newlines.</returns>
    public string AllText()
    {
        lock (_gate)
        {
            return string.Join('\n', _logs.Concat(_spans).Concat(_metrics).Concat(_events));
        }
    }

    /// <summary>The number of ILogger messages captured (to prove the capture was actually listening).</summary>
    /// <returns>The log line count.</returns>
    public int LogCount()
    {
        lock (_gate)
        {
            return _logs.Count;
        }
    }

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new Capture(this, categoryName);

    /// <inheritdoc/>
    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (eventSource.Name.StartsWith("OpenTelemetry", StringComparison.Ordinal))
        {
            EnableEvents(eventSource, EventLevel.LogAlways);
        }
    }

    /// <inheritdoc/>
    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        lock (_gate)
        {
            _events.Add(eventData.Message + "|" + string.Join(",", eventData.Payload?.Select(p => p?.ToString()) ?? Array.Empty<string?>()));
        }
    }

    /// <summary>Stops listening.</summary>
    public override void Dispose()
    {
        _activityListener.Dispose();
        _meterListener.Dispose();
        base.Dispose();
    }

    /// <summary>Stores one metric measurement as "meter/name=value|tags" under a lock.</summary>
    private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var text = $"{instrument.Meter.Name}/{instrument.Name}={value}|" + string.Join(',', tags.ToArray().Select(t => $"{t.Key}={t.Value}"));
        lock (_gate)
        {
            _metrics.Add(text);
        }
    }

    private sealed class Capture : ILogger
    {
        private readonly SentinelCapture _owner;
        private readonly string _category;

        /// <summary>Creates a logger for one category that writes into its owning capture.</summary>
        public Capture(SentinelCapture owner, string category)
        {
            _owner = owner;
            _category = category;
        }

        /// <inheritdoc/>
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        /// <inheritdoc/>
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc/>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var line = $"{logLevel}|{_category}|{formatter(state, exception)}|{exception}";
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
            {
                line += "|" + string.Join(',', pairs.Select(p => $"{p.Key}={p.Value}"));
            }

            lock (_owner._gate)
            {
                _owner._logs.Add(line);
            }
        }
    }
}
