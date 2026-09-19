// File: NodeId.cs
// Strongly-typed identifier for a single node within a workflow graph (the unit an
// LLM call is attributed to on an emitted LLM span). Unlike RunId/TenantId/
// WorkflowVersionId, NodeId is not attached once via ITraceEnricher - it varies per
// LLM call within the same run, so it travels as a field on LlmCallTelemetry rather
// than as ambient baggage. Same local-stand-in rationale as RunId.cs in this folder.

namespace AgentPlatform.Observability.Domain.ValueObjects;

/// <summary>
/// Strongly-typed wrapper around the identifier of a single node in a workflow graph.
/// </summary>
/// <param name="Value">The underlying node identifier, unique within its workflow graph.</param>
public readonly record struct NodeId(string Value)
{
    /// <summary>
    /// One sentence: renders the underlying node identifier as-is.
    /// </summary>
    /// <returns>The node identifier string.</returns>
    public override string ToString() => Value;
}
