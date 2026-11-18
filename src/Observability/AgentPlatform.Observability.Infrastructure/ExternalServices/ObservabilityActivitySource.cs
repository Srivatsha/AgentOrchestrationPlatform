// File: ObservabilityActivitySource.cs
// The one ActivitySource this library uses to create real System.Diagnostics.Activity
// instances (the .NET runtime's native OTel data model - TraceId/SpanId/Baggage/Tags).
// This is its own file because of a genuinely non-obvious .NET gotcha this library
// depends on: ActivitySource.StartActivity() silently returns null unless some
// ActivityListener has subscribed and opted to sample it. EnsureListenerRegistered()
// exists specifically to make that subscription real - without it, EnrichCurrentTrace
// would silently produce no Activity at all, and the correlation test would fail with
// no obvious cause.

using System.Diagnostics;

namespace AgentPlatform.Observability.Infrastructure.ExternalServices;

/// <summary>
/// Holds the single, process-wide <see cref="ActivitySource"/> this library's
/// implementations use, plus the one-time listener registration that makes it
/// actually produce non-null Activities.
/// </summary>
public static class ObservabilityActivitySource
{
    /// <summary>The name every Activity this library creates is tagged with as its source.</summary>
    public const string Name = "AgentPlatform.Observability";

    /// <summary>The shared source instance used by ActivityTraceEnricher and OpenInferenceLlmSpanEmitter.</summary>
    public static readonly ActivitySource Source = new(Name, "1.0.0");

    private static int _listenerRegistered;

    /// <summary>
    /// Registers a process-wide <see cref="ActivityListener"/> that samples every
    /// Activity from <see cref="Source"/>, if one hasn't been registered already.
    /// Idempotent and safe to call from multiple composition roots / test fixtures.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Use an interlocked flag so concurrent callers only register once - a
    ///    second ActivityListener for the same source would just double-fire
    ///    callbacks, not add correctness, so this guards against that rather
    ///    than against a real race hazard.
    /// 2. The registered listener's Sample callback unconditionally returns
    ///    AllDataAndRecorded - this library's own ISamplingPolicy (not the
    ///    .NET Activity API's sampling knob) is what actually decides whether
    ///    a span reaches an exporter, so the Activity layer itself must not
    ///    drop anything before that decision is made.
    /// </remarks>
    public static void EnsureListenerRegistered()
    {
        if (Interlocked.Exchange(ref _listenerRegistered, 1) == 1)
        {
            return;
        }

        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = (ref ActivityCreationOptions<string> options) => ActivitySamplingResult.AllDataAndRecorded,
        };

        ActivitySource.AddActivityListener(listener);
    }
}
