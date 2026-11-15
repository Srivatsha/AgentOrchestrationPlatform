// File: TraceContextCarrier.cs
// W3C trace-context helpers on BCL types only. A run crosses a durable boundary (the Platform API writes
// a Durable Task orchestration input; the Runner executes it later, possibly after a restart), so the
// trace context travels as two plain strings (traceparent, tracestate) inside the orchestration input.
// These helpers capture the strings from the ambient Activity at run start and restore them in the
// Runner's ACTIVITIES (never in orchestrator code, which must stay replay-safe and so never reads
// Activity.Current).

using System.Diagnostics;

namespace AgentPlatform.Observability.Application.Telemetry;

/// <summary>Captures and restores W3C trace context carried as strings.</summary>
public static class TraceContextCarrier
{
    /// <summary>
    /// Captures the ambient activity's W3C context as strings.
    /// </summary>
    /// <param name="traceParent">The traceparent value, or null when there is no ambient activity.</param>
    /// <param name="traceState">The tracestate value, or null when there is none.</param>
    /// <remarks>
    /// Steps:
    /// 1. Read Activity.Current; with none (or a non-W3C id) both outputs are null.
    /// 2. Otherwise return its Id (W3C traceparent form) and TraceStateString.
    /// </remarks>
    public static void Capture(out string? traceParent, out string? traceState)
    {
        var current = Activity.Current;
        if (current is null || current.IdFormat != ActivityIdFormat.W3C || string.IsNullOrEmpty(current.Id))
        {
            traceParent = null;
            traceState = null;
            return;
        }

        traceParent = current.Id;
        traceState = string.IsNullOrEmpty(current.TraceStateString) ? null : current.TraceStateString;
    }

    /// <summary>
    /// Parses a captured context back into an <see cref="ActivityContext"/>.
    /// </summary>
    /// <param name="traceParent">The traceparent string; null or malformed yields false.</param>
    /// <param name="traceState">The optional tracestate string.</param>
    /// <param name="context">The parsed context (remote) when this returns true.</param>
    /// <returns>True when the context parsed.</returns>
    public static bool TryRestore(string? traceParent, string? traceState, out ActivityContext context)
    {
        context = default;
        return !string.IsNullOrWhiteSpace(traceParent)
            && ActivityContext.TryParse(traceParent, traceState, isRemote: true, out context);
    }

    /// <summary>
    /// Starts an activity as a child of a captured context; with no usable context it starts a new root.
    /// </summary>
    /// <param name="source">The source to start the activity on.</param>
    /// <param name="name">The activity name.</param>
    /// <param name="kind">The activity kind.</param>
    /// <param name="traceParent">The captured traceparent, if any.</param>
    /// <param name="traceState">The captured tracestate, if any.</param>
    /// <param name="startTime">An explicit start time, or default for now.</param>
    /// <returns>The started activity, or null when nothing is listening.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Try to restore the captured context.
    /// 2. If restored, start with it as the explicit parent so the new span joins the caller's trace.
    /// 3. Otherwise start with a default parent context so the span is a fresh root, never accidentally
    ///    attached to whatever ambient activity a worker thread happens to carry.
    /// </remarks>
    public static Activity? StartChild(ActivitySource source, string name, ActivityKind kind, string? traceParent, string? traceState, DateTimeOffset startTime = default)
    {
        if (TryRestore(traceParent, traceState, out var restored))
        {
            return source.StartActivity(name, kind, restored, tags: null, links: null, startTime: startTime);
        }

        return StartRoot(source, name, kind, links: null, startTime);
    }

    /// <summary>
    /// Starts an activity that is guaranteed to be a new trace root, optionally linked to other contexts.
    /// </summary>
    /// <param name="source">The source to start the activity on.</param>
    /// <param name="name">The activity name.</param>
    /// <param name="kind">The activity kind.</param>
    /// <param name="links">Optional links to related spans (for example the trigger fire that started a run).</param>
    /// <param name="startTime">An explicit start time, or default for now.</param>
    /// <returns>The started activity, or null when nothing is listening.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A default parent context makes .NET fall back to the ambient Activity.Current, so the ambient
    ///    activity is cleared first (and restored afterwards on this execution context's behalf by the
    ///    caller stopping the new activity, whose parent is then null).
    /// 2. Start the activity with the links and the explicit start time.
    /// </remarks>
    public static Activity? StartRoot(ActivitySource source, string name, ActivityKind kind, IEnumerable<ActivityLink>? links, DateTimeOffset startTime = default)
    {
        var ambient = Activity.Current;
        Activity.Current = null;
        var started = source.StartActivity(name, kind, default(ActivityContext), tags: null, links: links, startTime: startTime);
        if (started is null)
        {
            Activity.Current = ambient;
        }

        return started;
    }
}
