// File: RunSpanTrackerTests.cs
// build-opentelemetry: unit tests of the Runner's RunSpanTracker (the run span and node spans created inside DTF activities), using only the
// BCL ActivityListener (no OpenTelemetry type). They pin four behaviours the end-to-end tests do not reach:
//   * a Worker restart: CompleteRun with no open run span starts a back-dated run span under the recorded parent, from the recorded start time;
//   * a sub-orchestration (instance id with a ":w" suffix) hangs its node spans under the ROOT instance's open run span;
//   * a run span open longer than the age limit is stopped as "abandoned" the next time a run starts (using the tracker's internal clock seam);
//   * a cancelled run ends its span with outcome "cancelled" and without an Error status (a failed run gets Error).
// The listener sees every span other test classes emit through the same process-wide source, so each test uses its own run id and reads back
// only spans tagged with it.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Collections.Concurrent;
using System.Diagnostics;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.Observability.Application.Telemetry;
using Xunit;

/// <summary>Behaviour of <see cref="RunSpanTracker"/> without any exporter.</summary>
public sealed class RunSpanTrackerTests : IDisposable
{
    private readonly ConcurrentQueue<Activity> _stopped = new();
    private readonly ActivityListener _listener;

    /// <summary>Starts a listener that records every platform span as it stops.</summary>
    public RunSpanTrackerTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == TelemetryNames.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => _stopped.Enqueue(activity),
        };
        ActivitySource.AddActivityListener(_listener);
    }

    /// <summary>Removes the listener.</summary>
    public void Dispose() => _listener.Dispose();

    /// <summary>Builds a node context for a run carrying the given traceparent and optional run start time.</summary>
    private static NodeContext Node(Guid runId, string traceParent, DateTime? started = null, string nodeId = "n1") =>
        new(runId, Guid.NewGuid(), nodeId, "test.echo", new Dictionary<string, string>(), 1, null, null, TraceParent: traceParent, RunStartedUtc: started);

    /// <summary>
    /// Makes a random sampled W3C traceparent and returns its trace and span ids so tests can assert parentage.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Create random trace and span ids.
    /// 2. Format them as version 00 with the sampled flag.
    /// </remarks>
    private static string NewTraceParent(out ActivityTraceId traceId, out ActivitySpanId spanId)
    {
        traceId = ActivityTraceId.CreateRandom();
        spanId = ActivitySpanId.CreateRandom();
        return $"00-{traceId}-{spanId}-01";
    }

    /// <summary>Returns the stopped spans of one operation that belong to the given run.</summary>
    private List<Activity> SpansOf(Guid runId, string operation) =>
        _stopped.Where(a => a.OperationName == operation && (string?)a.GetTagItem(TelemetryAttributeNames.PlatformRunId) == runId.ToString()).ToList();

    /// <summary>After a Worker restart no run span is open, so the end-of-run call starts one under the recorded parent with the recorded start time.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Build a tracker that has never seen the run (the restarted process), and a record carrying the traceparent and an earlier start.
    /// 2. Call CompleteRun.
    /// 3. Assert one run span stopped: its parent and trace are the recorded ones, its start time is the recorded start, outcome succeeded.
    /// </remarks>
    [Fact]
    public void CompleteRun_WithNoOpenSpan_AfterWorkerRestart_UsesRecordedParentAndStartTime()
    {
        var instanceId = Guid.NewGuid().ToString();
        var traceParent = NewTraceParent(out var traceId, out var parentSpan);
        var started = DateTime.UtcNow.AddMinutes(-7);
        var tracker = new RunSpanTracker();

        tracker.CompleteRun(new RunEndRecord(instanceId, RecordedRunStatus.Completed, null, traceParent, null, started));

        var run = Assert.Single(SpansOf(Guid.Parse(instanceId), TelemetryNames.RunActivity));
        Assert.Equal(traceId, run.TraceId);
        Assert.Equal(parentSpan, run.ParentSpanId);
        Assert.Equal(ActivityKind.Consumer, run.Kind);
        Assert.True(Math.Abs((run.StartTimeUtc - started).TotalMilliseconds) < 1, $"start {run.StartTimeUtc:o} vs recorded {started:o}");
        Assert.Equal("succeeded", run.GetTagItem(TelemetryAttributeNames.PlatformOutcome));
    }

    /// <summary>A sub-orchestration (":w" instance id) puts its node spans under the root instance's open run span, in the root's trace.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Run the root's first node, which opens the run span.
    /// 2. Run a node for the child instance "root:w1" and another for the grandchild "root:w1:w2".
    /// 3. Assert both node spans are children of the root's run span and share its trace id, and that no second run span was started.
    /// </remarks>
    [Fact]
    public void StartNode_ForSubOrchestration_IsAChildOfTheRootRunSpan()
    {
        var runId = Guid.NewGuid();
        var rootInstance = runId.ToString();
        var traceParent = NewTraceParent(out var traceId, out _);
        var tracker = new RunSpanTracker();

        using (tracker.StartNode(rootInstance, Node(runId, traceParent, DateTime.UtcNow))) { }
        using (tracker.StartNode(rootInstance + ":w1", Node(runId, traceParent, nodeId: "child"))) { }
        using (tracker.StartNode(rootInstance + ":w1:w2", Node(runId, traceParent, nodeId: "grandchild"))) { }
        tracker.CompleteRun(new RunEndRecord(rootInstance, RecordedRunStatus.Completed, null, traceParent, null, DateTime.UtcNow));

        var run = Assert.Single(SpansOf(runId, TelemetryNames.RunActivity));
        var nodes = SpansOf(runId, TelemetryNames.NodeActivity);
        Assert.Equal(3, nodes.Count);
        Assert.All(nodes, n =>
        {
            Assert.Equal(run.SpanId, n.ParentSpanId);
            Assert.Equal(traceId, n.TraceId);
        });
    }

    /// <summary>A run span left open past the age limit is stopped as "abandoned" when the next run starts, and an open one younger than the limit is kept.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Build a tracker with a fake clock and a 10 minute limit; start run A's first node.
    /// 2. Advance the clock 5 minutes and start run B: A must still be open.
    /// 3. Advance the clock 6 more minutes (A is now 11 minutes old) and start run C.
    /// 4. Assert A's run span stopped with outcome "abandoned" while B's did not stop.
    /// </remarks>
    [Fact]
    public void StartNode_EvictsRunSpansOlderThanTheLimit_AsAbandoned()
    {
        var now = new DateTime(2026, 11, 14, 12, 0, 0, DateTimeKind.Utc);
        var tracker = new RunSpanTracker(() => now, TimeSpan.FromMinutes(10));
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        using (tracker.StartNode(a.ToString(), Node(a, NewTraceParent(out _, out _), now))) { }
        now = now.AddMinutes(5);
        using (tracker.StartNode(b.ToString(), Node(b, NewTraceParent(out _, out _), now))) { }
        Assert.Empty(SpansOf(a, TelemetryNames.RunActivity));

        now = now.AddMinutes(6);
        using (tracker.StartNode(c.ToString(), Node(c, NewTraceParent(out _, out _), now))) { }

        var abandoned = Assert.Single(SpansOf(a, TelemetryNames.RunActivity));
        Assert.Equal("abandoned", abandoned.GetTagItem(TelemetryAttributeNames.PlatformOutcome));
        Assert.Empty(SpansOf(b, TelemetryNames.RunActivity));
    }

    /// <summary>A cancelled run ends its span with outcome "cancelled" and no Error status; a failed run gets Error.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Open a run span with a node, then complete the run as Cancelled; do the same for a second run completed as Failed.
    /// 2. Assert the cancelled span has outcome "cancelled" and status Unset, and the failed span has outcome "failed" and status Error.
    /// </remarks>
    [Fact]
    public void CompleteRun_Cancelled_RecordsCancelledOutcome_WithoutErrorStatus()
    {
        var cancelled = Guid.NewGuid();
        var failed = Guid.NewGuid();
        var tracker = new RunSpanTracker();
        foreach (var (id, status) in new[] { (cancelled, RecordedRunStatus.Cancelled), (failed, RecordedRunStatus.Failed) })
        {
            var traceParent = NewTraceParent(out _, out _);
            using (tracker.StartNode(id.ToString(), Node(id, traceParent, DateTime.UtcNow))) { }
            tracker.CompleteRun(new RunEndRecord(id.ToString(), status, null, traceParent, null, DateTime.UtcNow));
        }

        var cancelledSpan = Assert.Single(SpansOf(cancelled, TelemetryNames.RunActivity));
        Assert.Equal("cancelled", cancelledSpan.GetTagItem(TelemetryAttributeNames.PlatformOutcome));
        Assert.Equal(ActivityStatusCode.Unset, cancelledSpan.Status);
        var failedSpan = Assert.Single(SpansOf(failed, TelemetryNames.RunActivity));
        Assert.Equal("failed", failedSpan.GetTagItem(TelemetryAttributeNames.PlatformOutcome));
        Assert.Equal(ActivityStatusCode.Error, failedSpan.Status);
    }
}
