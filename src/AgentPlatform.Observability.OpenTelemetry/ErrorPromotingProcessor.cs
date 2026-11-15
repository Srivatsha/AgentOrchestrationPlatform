// File: ErrorPromotingProcessor.cs
// Companion to RatioKeepErrorsSampler. Registered BEFORE the exporter processors so that, when a span ends
// in Error but was not sampled by the ratio, its Recorded trace flag is switched on and the exporter
// processor (which only exports Recorded spans) then exports it. This is what makes "always keep error
// spans regardless of sample rate" true for the OTLP path.

using System.Diagnostics;
using OtelTrace = OpenTelemetry.BaseProcessor<System.Diagnostics.Activity>;

namespace AgentPlatform.Observability.OpenTelemetry;

/// <summary>Promotes spans that ended in Error so they are exported even when the sampler rejected their trace.</summary>
public sealed class ErrorPromotingProcessor : OtelTrace
{
    /// <summary>
    /// Called when a span ends.
    /// </summary>
    /// <param name="data">The finished span.</param>
    /// <remarks>
    /// Steps:
    /// 1. If the span is already sampled, or was silenced by the public trace edge (its parent came from an untrusted
    ///    caller), do nothing.
    /// 2. If it ended with Error status, set the Recorded trace flag so downstream exporter processors keep it.
    /// </remarks>
    public override void OnEnd(Activity data)
    {
        if (data.GetCustomProperty(PublicTraceEdgeMiddleware.SuppressedKey) is not null)
        {
            return;
        }

        if (!data.Recorded && data.Status == ActivityStatusCode.Error)
        {
            data.ActivityTraceFlags |= ActivityTraceFlags.Recorded;
        }
    }
}
