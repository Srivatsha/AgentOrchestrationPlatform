// File: GraphDocumentDto.cs
// The flat, invariant-free wire shape LoadGraphActivity actually returns and DTF replays -
// WorkflowGraphDocument's own constructor enforces real invariants (unreachable-node checks,
// duplicate ids), which makes it unsuitable for direct JSON round-tripping through a DTF activity
// result (a malformed-but-already-recorded history entry would throw on every future replay
// instead of only at initial construction). Mirrors build-walking-skeleton's own
// GraphDocumentDto/GraphDocumentMapper split precedent exactly.

namespace AgentPlatform.AgentRunner.Application.Dtos;

using AgentPlatform.AgentRunner.Domain.Enums;

/// <summary>The wire-shaped DTO for one graph node.</summary>
public sealed record GraphNodeDto(string NodeId, string NodeType, string? DisplayName, Dictionary<string, string> Properties);

/// <summary>The wire-shaped DTO for one graph edge.</summary>
public sealed record GraphEdgeDto(string EdgeId, string FromNodeId, string ToNodeId, EdgeConditionType ConditionType);

/// <summary>The wire-shaped DTO for a whole graph document, as returned by <c>LoadGraphActivity</c>.</summary>
public sealed record GraphDocumentDto(string StartNodeId, List<GraphNodeDto> Nodes, List<GraphEdgeDto> Edges);
