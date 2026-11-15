// File: SanitizingProcessor.cs
// Last line of defence before spans reach an exporter (security controls T8, T10/T12). Instrumentation libraries
// attach text the platform does not control: an HTTP client failure's message, a SQL error message, URLs, client
// addresses. Exception EVENTS are switched off at the source (RecordException=false), but the span status
// description and some tags can still carry free text. This processor runs when a span ends, before the exporter
// processors, and (1) passes the status description through the shared IRedactionFilter, (2) removes query text, SQL text,
// client address and user agent, and (3) redacts the string tags of spans created by instrumentation libraries (not the
// platform's own, whose values are ids and numbers). It never throws: telemetry must not break a request.

using System.Diagnostics;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Telemetry;
using OtelProcessor = OpenTelemetry.BaseProcessor<System.Diagnostics.Activity>;

namespace AgentPlatform.Observability.OpenTelemetry;

/// <summary>Redacts and trims free text on spans as they end.</summary>
public sealed class SanitizingProcessor : OtelProcessor
{
    private static readonly string[] RemovedTags =
    {
        "url.query", "db.statement", "db.query.text", "http.url",
        TelemetryAttributeNames.ClientAddress, TelemetryAttributeNames.UserAgentOriginal, "network.peer.address", "client.port",
    };

    private static int _layoutWarned;

    private readonly IRedactionFilter _filter;
    private readonly Action<Activity> _eventDropper;

    /// <summary>Creates the processor.</summary>
    /// <param name="filter">The shared redaction filter.</param>
    public SanitizingProcessor(IRedactionFilter filter) : this(filter, DropExceptionEvents)
    {
    }

    /// <summary>Test seam: creates the processor with a replacement for the exception-event backstop.</summary>
    /// <param name="filter">The shared redaction filter.</param>
    /// <param name="eventDropper">The backstop that removes exception events (may throw; the processor must still sanitize tags).</param>
    internal SanitizingProcessor(IRedactionFilter filter, Action<Activity> eventDropper)
    {
        _filter = filter;
        _eventDropper = eventDropper;
    }

    /// <summary>
    /// Sanitizes a finished span.
    /// </summary>
    /// <param name="data">The finished span.</param>
    /// <remarks>
    /// Steps:
    /// 1. Error span: for an instrumentation-library span DROP the status description (it is an exception message, free text the
    ///    platform does not control, for example a SQL error naming an object); for the platform's own spans redact it. The Error
    ///    status itself is always kept.
    /// 2. Remove the tags in the removal list (query string, SQL text, client address, user agent).
    /// 3. For a span whose source is an instrumentation library (not the platform's own source), redact every string tag
    ///    value except the stable semantic-convention keys that never hold free text.
    /// 4. Swallow any failure of steps 1-3: sanitizing must never fail a request.
    /// 5. Last, in its own try/catch, drop any span event named "exception" (a backstop to RecordException=false: its message and
    ///    stack are free text). It runs after the tag steps so a failure of this reflection-based step cannot skip them.
    /// </remarks>
    public override void OnEnd(Activity data)
    {
        try
        {
            if (data.Status == ActivityStatusCode.Error && !string.IsNullOrEmpty(data.StatusDescription))
            {
                data.SetStatus(ActivityStatusCode.Error, IsInstrumentationSource(data.Source.Name) ? null : _filter.Redact(data.StatusDescription));
            }

            foreach (var key in RemovedTags)
            {
                if (data.GetTagItem(key) is not null)
                {
                    data.SetTag(key, null);
                }
            }

            if (IsInstrumentationSource(data.Source.Name))
            {
                foreach (var tag in data.TagObjects.ToList())
                {
                    if (tag.Value is string text && !text.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !IsStructural(tag.Key))
                    {
                        var redacted = _filter.Redact(text);
                        if (!ReferenceEquals(redacted, text) && redacted != text)
                        {
                            data.SetTag(tag.Key, redacted);
                        }
                    }
                    else if (tag.Value is string url && url.StartsWith("http", StringComparison.OrdinalIgnoreCase) && tag.Key != "url.full")
                    {
                        data.SetTag(tag.Key, _filter.Redact(url));
                    }
                }
            }
        }
        catch (Exception)
        {
            // Never fail a request because of telemetry.
        }

        try
        {
            _eventDropper(data);
        }
        catch (Exception)
        {
            // The backstop failing must not matter: the tag steps above already ran.
        }
    }

    /// <summary>Removes span events named "exception" from a finished span.</summary>
    /// <param name="data">The finished span.</param>
    /// <remarks>
    /// Steps:
    /// 1. Return at once when the span has no such event.
    /// 2. Otherwise keep every other event and replace the span's event list (Activity.Events is read-only, so the list is rebuilt through the
    ///    typed enumerator: the exception events are the only ones removed).
    /// </remarks>
    private static void DropExceptionEvents(Activity data)
    {
        if (!data.Events.Any(e => e.Name == "exception"))
        {
            return;
        }

        var keep = data.Events.Where(e => e.Name != "exception").ToList();
        var field = typeof(Activity).GetField("_events", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        if (field is null)
        {
            // The runtime layout changed: leave the events alone rather than duplicate them (RecordException=false is the primary control).
            // Log once, with no span data, so the gap is visible.
            if (Interlocked.Exchange(ref _layoutWarned, 1) == 0)
            {
                System.Diagnostics.Trace.TraceWarning("SanitizingProcessor: Activity._events not found; exception-event backstop is inactive (RecordException=false remains the primary control).");
            }

            return;
        }

        field.SetValue(data, null);
        foreach (var e in keep)
        {
            data.AddEvent(e);
        }
    }

    /// <summary>True for the sources of the ASP.NET Core, HttpClient and SQL client instrumentation (whose tags can hold free text).</summary>
    /// <param name="source">The activity source name.</param>
    /// <returns>True for instrumentation-library sources; false for the platform's own sources, whose tags are ids and numbers.</returns>
    private static bool IsInstrumentationSource(string source) =>
        source.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) || source.StartsWith("System.Net.Http", StringComparison.Ordinal)
        || source.StartsWith("OpenTelemetry.Instrumentation", StringComparison.Ordinal) || source.StartsWith("Microsoft.Data", StringComparison.Ordinal)
        || source.StartsWith("System.Data", StringComparison.Ordinal);

    /// <summary>True for keys that carry fixed vocabulary or ids rather than free text.</summary>
    /// <param name="key">The tag key.</param>
    /// <returns>True when redaction would only risk damaging an id or enum value.</returns>
    private static bool IsStructural(string key) =>
        key is "http.request.method" or "http.route" or "network.protocol.version" or "server.address" or "url.scheme" or "url.path" or "error.type";
}
