// File: PlatformContextPropagator.cs
// The platform's own trace-context propagator, built on the BCL DistributedContextPropagator (no OpenTelemetry
// types). The .NET default propagator writes W3C traceparent, tracestate AND baggage on every outbound HttpClient
// call and reads all three from every inbound request. For this platform that is unsafe (security controls T1/T4):
//   * baggage and tracestate carry free text a caller or a downstream service chooses, and outbound they would
//     travel to model providers and tenant-defined tool and webhook hosts;
//   * an inbound baggage item would be copied onto the server span.
// This propagator therefore speaks W3C TraceContext's traceparent ONLY: it injects traceparent (optionally only to
// an allow-list of hosts), extracts traceparent, and never reads or writes tracestate or baggage. It is registered
// as DistributedContextPropagator.Current and in DI by the adapter, so ASP.NET Core hosting and the HttpClient
// handler both use it.

using System.Diagnostics;

namespace AgentPlatform.Observability.Application.Telemetry;

/// <summary>A traceparent-only <see cref="DistributedContextPropagator"/> with an optional outbound host allow-list.</summary>
public sealed class PlatformContextPropagator : DistributedContextPropagator
{
    private const string TraceParentHeader = "traceparent";

    private static readonly string[] FieldNames = { TraceParentHeader };

    private readonly DistributedContextPropagator _w3c = CreateDefaultPropagator();
    private readonly HashSet<string> _allowedHosts;

    /// <summary>
    /// Creates the propagator.
    /// </summary>
    /// <param name="allowedHosts">
    /// Host names that may receive a traceparent on outbound HTTP calls; null or empty means every host. Loopback
    /// hosts are always allowed.
    /// </param>
    public PlatformContextPropagator(IEnumerable<string>? allowedHosts = null)
    {
        _allowedHosts = new HashSet<string>(
            (allowedHosts ?? Array.Empty<string>()).Select(h => h.Trim()).Where(h => h.Length > 0),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc/>
    public override IReadOnlyCollection<string> Fields => FieldNames;

    /// <summary>
    /// Writes the traceparent of <paramref name="activity"/> into an outgoing carrier.
    /// </summary>
    /// <param name="activity">The activity whose context is sent; null sends nothing.</param>
    /// <param name="carrier">The outgoing carrier (an HttpRequestMessage for HttpClient calls).</param>
    /// <param name="setter">Writes one header into the carrier.</param>
    /// <remarks>
    /// Steps:
    /// 1. Do nothing without an activity, a setter, or a W3C-format id.
    /// 2. For an HttpRequestMessage carrier with an allow-list configured, do nothing when the target host is not on it
    ///    (and is not loopback), so a trace id does not reach providers or tenant hosts (T4).
    /// 3. Write the traceparent header only. Tracestate and baggage are never written (T1).
    /// </remarks>
    public override void Inject(Activity? activity, object? carrier, PropagatorSetterCallback? setter)
    {
        if (activity is null || setter is null || activity.IdFormat != ActivityIdFormat.W3C || string.IsNullOrEmpty(activity.Id))
        {
            return;
        }

        if (_allowedHosts.Count > 0 && carrier is HttpRequestMessage request && !IsAllowed(request.RequestUri))
        {
            return;
        }

        setter(carrier, TraceParentHeader, activity.Id);
    }

    /// <summary>
    /// Reads the incoming traceparent; tracestate is deliberately dropped.
    /// </summary>
    /// <param name="carrier">The incoming carrier (the request headers).</param>
    /// <param name="getter">Reads a header from the carrier.</param>
    /// <param name="traceId">The traceparent value, or null.</param>
    /// <param name="traceState">Always null: an inbound tracestate is never adopted or stored (T4).</param>
    public override void ExtractTraceIdAndState(object? carrier, PropagatorGetterCallback? getter, out string? traceId, out string? traceState)
    {
        _w3c.ExtractTraceIdAndState(carrier, getter, out traceId, out _);
        traceState = null;
    }

    /// <summary>
    /// Returns no baggage: inbound baggage is never read (T1).
    /// </summary>
    /// <param name="carrier">The incoming carrier.</param>
    /// <param name="getter">Reads a header from the carrier.</param>
    /// <returns>Always null.</returns>
    public override IEnumerable<KeyValuePair<string, string?>>? ExtractBaggage(object? carrier, PropagatorGetterCallback? getter) => null;

    /// <summary>Decides whether a traceparent may be sent to the given URI under the allow-list.</summary>
    /// <param name="uri">The request URI, if known.</param>
    /// <returns>True for loopback hosts and hosts on the allow-list.</returns>
    private bool IsAllowed(Uri? uri) =>
        uri is { IsAbsoluteUri: true } && (uri.IsLoopback || _allowedHosts.Contains(uri.Host));
}
