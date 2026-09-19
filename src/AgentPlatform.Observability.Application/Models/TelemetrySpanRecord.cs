// File: TelemetrySpanRecord.cs
// The single normalized span shape every ITelemetryExporter implementation accepts,
// per the LSP note in component-technical-specification.md §13's SOLID application:
// "every ITelemetryExporter accepts the same normalized span/metric shape, so adding
// a second exporter (dual-writing during a migration) never requires touching call
// sites." Both a general trace span (emitted by ITraceEnricher) and an LLM span
// (emitted by ILlmSpanEmitter) are represented as one of these - only SpanKind and
// the attribute set differ.

namespace AgentPlatform.Observability.Application.Models;

/// <summary>
/// A normalized, exporter-agnostic representation of one emitted span.
/// </summary>
/// <param name="TraceId">The W3C trace identifier this span belongs to.</param>
/// <param name="SpanId">This span's own identifier, unique within its trace.</param>
/// <param name="SpanName">A short, stable name for the kind of operation this span represents (e.g. "run.start", "llm.call").</param>
/// <param name="SpanKind">Either "general" or "llm" - lets an exporter route or format differently without a second interface.</param>
/// <param name="StartTimeUtc">When the span started.</param>
/// <param name="Duration">How long the span's operation took.</param>
/// <param name="IsError">Whether this span represents a failure - error spans are always kept regardless of the configured sample rate.</param>
/// <param name="Attributes">The span's tags/attributes as flat string key-value pairs (already redacted, where applicable, before this record is built).</param>
public sealed record TelemetrySpanRecord(
    string TraceId,
    string SpanId,
    string SpanName,
    string SpanKind,
    DateTimeOffset StartTimeUtc,
    TimeSpan Duration,
    bool IsError,
    IReadOnlyDictionary<string, string> Attributes);
