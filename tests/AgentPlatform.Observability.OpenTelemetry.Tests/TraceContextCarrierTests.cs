// File: TraceContextCarrierTests.cs
// Tests of the W3C trace-context helpers that carry a run's trace across the durable boundary: capture, restore, joining the caller's
// trace as a child, and starting a genuine new root (optionally linked) even when an unrelated activity is ambient.

using System.Diagnostics;
using AgentPlatform.Observability.Application.Telemetry;
using Xunit;

namespace AgentPlatform.Observability.OpenTelemetry.Tests;

/// <summary>Trace context carrier behaviour.</summary>
public sealed class TraceContextCarrierTests
{
    /// <summary>Registers a listener that samples every platform activity so activities are real, and returns it for disposal.</summary>
    private static ActivityListener Listen()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == TelemetryNames.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    /// <summary>Capture with no ambient activity returns nulls; with one it returns a parseable traceparent.</summary>
    [Fact]
    public void Capture_RoundTripsThroughRestore()
    {
        TraceContextCarrier.Capture(out var none, out _);
        Assert.Null(none);

        using var listener = Listen();
        using var root = PlatformTelemetry.Source.StartActivity("root")!;
        root.TraceStateString = "vendor=1";
        TraceContextCarrier.Capture(out var traceParent, out var traceState);

        Assert.True(TraceContextCarrier.TryRestore(traceParent, traceState, out var restored));
        Assert.Equal(root.TraceId, restored.TraceId);
        Assert.Equal(root.SpanId, restored.SpanId);
        Assert.Equal("vendor=1", restored.TraceState);
        Assert.False(TraceContextCarrier.TryRestore("garbage", null, out _));
        Assert.False(TraceContextCarrier.TryRestore(null, null, out _));
    }

    /// <summary>A child started from captured strings shares the trace and has the captured span as its parent.</summary>
    [Fact]
    public void StartChild_JoinsTheCapturedTrace()
    {
        using var listener = Listen();
        string? parent;
        ActivityTraceId traceId;
        ActivitySpanId spanId;
        using (var origin = PlatformTelemetry.Source.StartActivity("origin")!)
        {
            TraceContextCarrier.Capture(out parent, out _);
            traceId = origin.TraceId;
            spanId = origin.SpanId;
        }

        Assert.Null(Activity.Current);
        using var child = TraceContextCarrier.StartChild(PlatformTelemetry.Source, "child", ActivityKind.Internal, parent, null)!;
        Assert.Equal(traceId, child.TraceId);
        Assert.Equal(spanId, child.ParentSpanId);
    }

    /// <summary>StartRoot begins a new trace even with an unrelated ambient activity, and carries the requested link.</summary>
    [Fact]
    public void StartRoot_IsANewTrace_WithLink_EvenWhenAnotherActivityIsAmbient()
    {
        using var listener = Listen();
        using var ambient = PlatformTelemetry.Source.StartActivity("ambient")!;
        var link = new ActivityLink(ambient.Context);

        using var root = TraceContextCarrier.StartRoot(PlatformTelemetry.Source, "run.start", ActivityKind.Producer, new[] { link })!;

        Assert.NotEqual(ambient.TraceId, root.TraceId);
        Assert.Equal(default, root.ParentSpanId);
        Assert.Equal(ambient.TraceId, Assert.Single(root.Links).Context.TraceId);
    }
}
