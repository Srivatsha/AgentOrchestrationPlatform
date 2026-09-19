// File: NodeExecutionResult.cs
// Output of executing exactly one node - what an INodeExecutor returns, and what
// flows back into the graph-walking algorithm (via Domain's NodeOutcome) to decide
// the next edge. Kept flat/JSON-friendly for the same reason as
// NodeExecutionRequest: it crosses the DTF activity boundary as-is.

using AgentPlatform.Skeleton.Domain.Enums;

namespace AgentPlatform.Skeleton.Application.Dtos;

/// <summary>The outcome of one node's execution, ready for the graph-walking algorithm to route on.</summary>
/// <param name="NodeId">The node this result belongs to, echoed from the originating <see cref="NodeExecutionRequest"/>.</param>
/// <param name="Outcome">Whether the node succeeded or failed, per <see cref="Domain.Entities.GraphEdge.IsEligible"/>'s routing rule.</param>
/// <param name="OutputSummary">A short, human-readable summary of what the node produced (trimmed - never a raw multi-KB payload).</param>
/// <param name="ErrorMessage">Populated only when <paramref name="Outcome"/> is <see cref="NodeOutcome.Failed"/>.</param>
public sealed record NodeExecutionResult(string NodeId, NodeOutcome Outcome, string? OutputSummary, string? ErrorMessage);
