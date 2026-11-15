// File: RunSpanTracker.cs
// Owns the Runner's tracing for one run: the long-lived "run" span and the short "node" spans under it.
// Orchestrator code cannot own spans (it must be deterministic and replay-safe, and replays many times), so
// spans are created ONLY inside DTF activities, from W3C trace context strings that the orchestrator copied
// out of the run input into the activity inputs (NodeContext / RunEndRecord).
//
// How one run becomes one trace: the Platform API captures the traceparent of its run-start span into the
// orchestration input; the first node activity of the run restores it and starts the "run" span as its child;
// every node span is a child of the run span; LLM and tool spans are children of the node span (the node
// span is the ambient Activity while the node executes); the end-of-run activity completes the run span and
// records the run metrics. If the Runner process restarts mid-run the open run span is gone with it, so the
// next node activity starts a new "run" span from the same traceparent and the original start time, which
// keeps the trace intact (the earlier run span simply never ends).
//
// Everything here is BCL System.Diagnostics plus platform seams (PlatformTelemetry, TraceContextCarrier): no
// OpenTelemetry type. With no listener subscribed every Start returns null and the cost is a few dictionary
// lookups.

using System.Collections.Concurrent;
using System.Diagnostics;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.Observability.Application.Telemetry;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>Creates and completes the run and node spans from activity inputs.</summary>
public sealed class RunSpanTracker
{
    private static readonly TimeSpan DefaultMaxOpenAge = TimeSpan.FromHours(12);

    private readonly ConcurrentDictionary<string, Entry> _open = new();
    private readonly Func<DateTime> _utcNow;
    private readonly TimeSpan _maxOpenAge;

    /// <summary>Creates a tracker using the system clock and the default 12 hour limit on how long a run span may stay open.</summary>
    public RunSpanTracker()
        : this(() => DateTime.UtcNow, DefaultMaxOpenAge)
    {
    }

    /// <summary>Creates a tracker with its own clock and open-span age limit (the seam the unit tests use to age spans without waiting).</summary>
    /// <param name="utcNow">Supplies the current UTC time.</param>
    /// <param name="maxOpenAge">How long a run span may stay open before the next run start evicts it as abandoned.</param>
    internal RunSpanTracker(Func<DateTime> utcNow, TimeSpan maxOpenAge)
    {
        _utcNow = utcNow;
        _maxOpenAge = maxOpenAge;
    }

    /// <summary>The process-wide instance used when a caller does not inject one (tests construct activities directly).</summary>
    public static RunSpanTracker Shared { get; } = new();

    private sealed record Entry(Activity Run, DateTime OpenedUtc);

    /// <summary>
    /// Starts the node span for one node activity, starting the run span first if this is the run's first node.
    /// </summary>
    /// <param name="instanceId">The DTF instance id of the orchestration executing the node.</param>
    /// <param name="node">The node's input, which carries the trace context strings and run identity.</param>
    /// <returns>A scope to complete and dispose when the node finishes; its Activity may be null when nothing listens.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Remember the ambient Activity so it can be restored afterwards (starting spans here would otherwise
    ///    leave a run or node span as "current" on the worker's execution context).
    /// 2. Work out the run span: a top-level instance gets or starts its own; a sub-workflow instance (its id
    ///    has a ":w" suffix) looks up its root's open run span.
    /// 3. Start the node span as a child of the run span, or - if no run span is open - as a child of the
    ///    context restored from the input, or a new root when neither exists.
    /// 4. Tag the node (run, tenant, node, type, visit, attempt) as span attributes ONLY. Platform ids are
    ///    never put in Activity baggage: baggage is propagated on every outbound HTTP call (security control T1).
    /// </remarks>
    public NodeSpanScope StartNode(string instanceId, NodeContext node)
    {
        var ambient = Activity.Current;
        try
        {
            var rootId = RootOf(instanceId);
            Activity? run = rootId == instanceId
                ? GetOrStartRun(instanceId, node)
                : _open.TryGetValue(rootId, out var rootEntry) ? rootEntry.Run : null;

            Activity.Current = null;
            var span = run is not null
                ? PlatformTelemetry.Source.StartActivity(TelemetryNames.NodeActivity, ActivityKind.Internal, run.Context)
                : TraceContextCarrier.StartChild(PlatformTelemetry.Source, TelemetryNames.NodeActivity, ActivityKind.Internal, node.TraceParent, node.TraceState);

            if (span is not null)
            {
                span.SetTag(TelemetryAttributeNames.PlatformRunId, node.RunId.ToString());
                span.SetTag(TelemetryAttributeNames.PlatformTenantId, node.TenantId.ToString());
                span.SetTag(TelemetryAttributeNames.PlatformNodeId, node.NodeId);
                span.SetTag(TelemetryAttributeNames.PlatformNodeType, node.NodeType);
                span.SetTag("node.visit", node.NodeVisitCount);
                span.SetTag("node.attempt", node.Attempt);
            }

            return new NodeSpanScope(span, ambient);
        }
        catch (Exception)
        {
            // Telemetry must never fail a node.
            Activity.Current = ambient;
            return new NodeSpanScope(null, ambient);
        }
    }

    /// <summary>
    /// Completes the run: ends the run span (starting a back-dated one if the process restarted) and records the run metrics.
    /// </summary>
    /// <param name="record">The end-of-run record carrying the outcome, the trace context strings and the run start time.</param>
    /// <remarks>
    /// Steps:
    /// 1. Work out the bounded outcome: cancelled, failed, or succeeded (a Completed run whose output says it
    ///    did not succeed counts as failed).
    /// 2. Take the open run span for this instance, or start one from the traceparent with the recorded start
    ///    time when none is open.
    /// 3. Tag the outcome, mark Error for a failed run, stop the span, restore the ambient Activity.
    /// 4. Record the run count and duration metrics (always, whether or not anything listens to spans).
    /// </remarks>
    public void CompleteRun(RunEndRecord record)
    {
        var ambient = Activity.Current;
        var outcome = record.Status == RecordedRunStatus.Cancelled ? "cancelled"
            : record.Status == RecordedRunStatus.Failed || record.Output is { Succeeded: false, Cancelled: false } ? "failed"
            : "succeeded";
        var started = record.RunStartedUtc ?? _utcNow();

        try
        {
            if (!_open.TryRemove(record.InstanceId, out var entry))
            {
                Activity.Current = null;
                var span = TraceContextCarrier.StartChild(PlatformTelemetry.Source, TelemetryNames.RunActivity, ActivityKind.Consumer, record.TraceParent, record.TraceState, new DateTimeOffset(DateTime.SpecifyKind(started, DateTimeKind.Utc)));
                entry = span is null ? null : new Entry(span, _utcNow());
                span?.SetTag(TelemetryAttributeNames.PlatformRunId, record.InstanceId);
            }

            if (entry is not null)
            {
                entry.Run.SetTag(TelemetryAttributeNames.PlatformOutcome, outcome);
                if (outcome == "failed")
                {
                    entry.Run.SetStatus(ActivityStatusCode.Error, "run failed");
                }

                entry.Run.Stop();
            }
        }
        catch (Exception)
        {
            // Telemetry must never fail the run's end-of-run bookkeeping.
        }
        finally
        {
            Activity.Current = ambient;
        }

        PlatformTelemetry.RecordRun(outcome, _utcNow() - started);
    }

    /// <summary>
    /// Gets the open run span for a top-level instance, or starts it.
    /// </summary>
    /// <param name="instanceId">The top-level instance id.</param>
    /// <param name="node">The node input, which carries the trace context and run start time.</param>
    /// <returns>The run span, or null when nothing listens.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Drop open spans older than the maximum open age (runs that never reached their end bookkeeping).
    /// 2. Return the open span if there is one.
    /// 3. Otherwise start "run" as a child of the restored context (a new root with none), back-dated to the
    ///    run's start, tag it and remember it under the instance id.
    /// </remarks>
    private Activity? GetOrStartRun(string instanceId, NodeContext node)
    {
        Evict();
        if (_open.TryGetValue(instanceId, out var existing))
        {
            return existing.Run;
        }

        var start = node.RunStartedUtc is { } s ? new DateTimeOffset(DateTime.SpecifyKind(s, DateTimeKind.Utc)) : default;
        Activity.Current = null;
        var run = TraceContextCarrier.StartChild(PlatformTelemetry.Source, TelemetryNames.RunActivity, ActivityKind.Consumer, node.TraceParent, node.TraceState, start);
        if (run is null)
        {
            return null;
        }

        run.SetTag(TelemetryAttributeNames.PlatformRunId, node.RunId.ToString());
        run.SetTag(TelemetryAttributeNames.PlatformTenantId, node.TenantId.ToString());
        return _open.GetOrAdd(instanceId, _ => new Entry(run, _utcNow())).Run;
    }

    /// <summary>Stops and removes run spans that have been open longer than the maximum age.</summary>
    private void Evict()
    {
        var cutoff = _utcNow() - _maxOpenAge;
        foreach (var pair in _open)
        {
            if (pair.Value.OpenedUtc < cutoff && _open.TryRemove(pair.Key, out var removed))
            {
                removed.Run.SetTag(TelemetryAttributeNames.PlatformOutcome, "abandoned");
                removed.Run.Stop();
            }
        }
    }

    /// <summary>
    /// Returns the top-level instance id from a possibly sub-workflow instance id.
    /// </summary>
    /// <param name="instanceId">An id such as "abc" or "abc:w1:w2".</param>
    /// <returns>The part before the first colon.</returns>
    private static string RootOf(string instanceId)
    {
        var i = instanceId.IndexOf(':');
        return i < 0 ? instanceId : instanceId[..i];
    }

    /// <summary>Handle for one node span: completes it from the node result and restores the ambient Activity on dispose.</summary>
    public sealed class NodeSpanScope : IDisposable
    {
        private readonly Activity? _ambient;

        /// <summary>The node span, or null when nothing is listening.</summary>
        public Activity? Activity { get; }

        /// <summary>
        /// Creates the scope around a started node span; only the tracker constructs it.
        /// </summary>
        /// <remarks>
        /// Steps:
        /// 1. Keep the node span (null when no listener is attached).
        /// 2. Remember the ambient Activity that was current before the span started, so Dispose can restore it.
        /// </remarks>
        internal NodeSpanScope(Activity? activity, Activity? ambient)
        {
            Activity = activity;
            _ambient = ambient;
        }

        /// <summary>
        /// Tags the node span with the result.
        /// </summary>
        /// <param name="result">The node's result.</param>
        /// <remarks>
        /// Steps:
        /// 1. Record the status name (bounded set).
        /// 2. A result that is neither Succeeded nor waiting for an external event marks the span Error and
        ///    records the error category name (never the message, which can carry upstream text).
        /// </remarks>
        public void SetResult(NodeResult result)
        {
            if (Activity is null)
            {
                return;
            }

            Activity.SetTag("node.status", result.Status.ToString());
            if (result.Status != NodeExecutionStatus.Succeeded && result.Status != NodeExecutionStatus.AwaitingExternalEvent)
            {
                Activity.SetStatus(ActivityStatusCode.Error, "node failed");
                if (result.ErrorCategory is { } category)
                {
                    Activity.SetTag(TelemetryAttributeNames.PlatformErrorCategory, category.ToString());
                }
            }
        }

        /// <summary>Marks the node span failed because the activity threw (type name only, no message).</summary>
        /// <param name="ex">The exception.</param>
        public void SetException(Exception ex)
        {
            Activity?.SetStatus(ActivityStatusCode.Error, "node threw");
            Activity?.SetTag(TelemetryAttributeNames.PlatformErrorCategory, ex.GetType().Name);
        }

        /// <summary>Stops the node span and restores the Activity that was ambient before it started.</summary>
        public void Dispose()
        {
            Activity?.Stop();
            System.Diagnostics.Activity.Current = _ambient;
        }
    }
}
