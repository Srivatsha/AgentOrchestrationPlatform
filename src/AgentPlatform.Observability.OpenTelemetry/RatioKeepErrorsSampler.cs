// File: RatioKeepErrorsSampler.cs
// Head sampler for the OpenTelemetry pipeline that implements the stated requirement "always keep error
// traces regardless of sample rate" as far as head sampling can. A plain ratio sampler drops a span before
// anyone knows it will fail. This sampler instead never drops outright: a span the ratio rejects is still
// RECORDED (so its status and exceptions are captured) but not marked sampled; the companion
// ErrorPromotingProcessor then promotes any recorded span that ended in Error so it is exported. Healthy
// spans of a rejected trace stay unexported. A whole-trace guarantee (keep the healthy siblings of a failed
// span) needs tail sampling in the collector, which is documented in docs/local-development.md.

using System.Diagnostics;
using OtelTrace = OpenTelemetry.Trace;

namespace AgentPlatform.Observability.OpenTelemetry;

/// <summary>Parent-based ratio sampler that records (but does not sample) the spans it would otherwise drop.</summary>
public sealed class RatioKeepErrorsSampler : OtelTrace.Sampler
{
    private readonly OtelTrace.TraceIdRatioBasedSampler _ratio;

    /// <summary>
    /// Creates the sampler.
    /// </summary>
    /// <param name="ratio">The fraction of new traces to sample, clamped to [0, 1].</param>
    public RatioKeepErrorsSampler(double ratio)
    {
        _ratio = new OtelTrace.TraceIdRatioBasedSampler(Math.Clamp(ratio, 0.0, 1.0));
        Description = $"RatioKeepErrorsSampler{{{ratio}}}";
    }

    /// <summary>
    /// Decides how a new span is handled.
    /// </summary>
    /// <param name="samplingParameters">The span's parent context, trace id and name.</param>
    /// <returns>RecordAndSample or RecordOnly; never Drop.</returns>
    /// <remarks>
    /// Steps:
    /// 1. With a valid parent context, follow the parent: sampled parent means sample; an unsampled
    ///    parent means record only (an error can still be promoted at the end).
    /// 2. With no parent, ask the ratio sampler (decided from the trace id, so every service agrees).
    /// 3. Translate a Drop into RecordOnly so errors stay observable.
    /// </remarks>
    public override OtelTrace.SamplingResult ShouldSample(in OtelTrace.SamplingParameters samplingParameters)
    {
        var parent = samplingParameters.ParentContext;
        if (parent.TraceId != default)
        {
            return (parent.TraceFlags & ActivityTraceFlags.Recorded) != 0
                ? new OtelTrace.SamplingResult(OtelTrace.SamplingDecision.RecordAndSample)
                : new OtelTrace.SamplingResult(OtelTrace.SamplingDecision.RecordOnly);
        }

        var decision = _ratio.ShouldSample(samplingParameters);
        return decision.Decision == OtelTrace.SamplingDecision.Drop
            ? new OtelTrace.SamplingResult(OtelTrace.SamplingDecision.RecordOnly)
            : decision;
    }
}
