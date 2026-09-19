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
    /// Attaches the run's correlation identifiers to the ambient trace so every span
    /// created for the remainder of this run - in this process and, via W3C baggage
    /// propagation headers, in any downstream service call - carries them automatically.
    /// </summary>
    /// <param name="runId">The run this trace belongs to.</param>
    /// <param name="tenantId">The tenant that owns this run.</param>
    /// <param name="versionId">The promoted workflow version being executed.</param>
    /// <remarks>
    /// Steps:
    /// 1. Attach RunId, TenantId, and WorkflowVersionId to the current
    ///    Activity as OTel baggage, so every downstream span - across
    ///    process and service boundaries - inherits them automatically.
    /// 2. This is called once, at the entry point of a run (Web API
    ///    dispatch, or orchestration start), not per span.
    /// </remarks>
    void EnrichCurrentTrace(RunId runId, TenantId tenantId, WorkflowVersionId versionId);
}
