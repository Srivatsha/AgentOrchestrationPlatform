// File: ITraceEnricher.cs
// The general-purpose (non-LLM) instrumentation port, per component-technical-specification.md
// §13. Kept as its own interface, separate from ILlmSpanEmitter, per the ISP note in that
// section's SOLID application: a service with no LLM calls never references LLM span types.

using AgentPlatform.Observability.Domain.ValueObjects;

namespace AgentPlatform.Observability.Application.Interfaces;

/// <summary>Enriches the ambient trace with platform-standard attributes on every span.</summary>
public interface ITraceEnricher
{
    /// <summary>
    /// Attaches the run's correlation identifiers to the ambient span (as attributes) and to the log scope, so the
    /// span and every log line written for the remainder of this call chain carry them. They are NOT propagated as
    /// W3C baggage: baggage travels on every outbound HTTP call, so platform ids never go there (security control T1).
    /// </summary>
    /// <param name="runId">The run this trace belongs to.</param>
    /// <param name="tenantId">The tenant that owns this run.</param>
    /// <param name="versionId">The promoted workflow version being executed.</param>
    /// <remarks>
    /// Steps:
    /// 1. Attach RunId, TenantId, and WorkflowVersionId to the current
    ///    Activity as tags (span attributes), never as baggage.
    /// 2. This is called once, at the entry point of a run (Web API
    ///    dispatch, or orchestration start), not per span.
    /// </remarks>
    void EnrichCurrentTrace(RunId runId, TenantId tenantId, WorkflowVersionId versionId);
}
