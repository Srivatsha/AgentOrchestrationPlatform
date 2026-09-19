// File: GraphDocumentDto.cs
// The wire/transfer shape of a workflow graph document - what actually crosses a
// process or serialization boundary (the DTF activity call that loads a graph, the
// JSON a future real Workflow Registry would hand back). This is deliberately a
// separate type from Domain's WorkflowGraphDocument: Domain's type enforces
// invariants in its constructor and is not meant to be constructed by a
// deserializer, while this Dto is a flat, JSON-friendly bag that Mapping/
// GraphDocumentMapper converts into (and out of) the validated Domain entity at
// the boundary.

using System.Collections.Generic;

namespace AgentPlatform.Skeleton.Application.Dtos;

/// <summary>Wire shape of one graph node - see <see cref="Domain.Entities.GraphNode"/> for the validated Domain equivalent.</summary>
/// <param name="NodeId">The node's unique identifier within its graph.</param>
/// <param name="NodeType">The discriminator used to resolve an <see cref="Interfaces.INodeExecutor"/>.</param>
/// <param name="DisplayName">Human-readable label for diagnostics/UI.</param>
/// <param name="Properties">Node-type-specific configuration, as flat string key/value pairs.</param>
public sealed record GraphNodeDto(string NodeId, string NodeType, string DisplayName, Dictionary<string, string> Properties);

/// <summary>Wire shape of one graph edge - see <see cref="Domain.Entities.GraphEdge"/> for the validated Domain equivalent.</summary>
/// <param name="EdgeId">The edge's unique identifier within its graph.</param>
/// <param name="FromNodeId">The source node id.</param>
/// <param name="ToNodeId">The destination node id.</param>
/// <param name="ConditionType">The eligibility rule, serialized as its enum name.</param>
public sealed record GraphEdgeDto(string EdgeId, string FromNodeId, string ToNodeId, Domain.Enums.EdgeConditionType ConditionType);

/// <summary>Wire shape of a whole graph document - see <see cref="Domain.Entities.WorkflowGraphDocument"/> for the validated Domain equivalent.</summary>
/// <param name="WorkflowId">The owning workflow's id.</param>
/// <param name="VersionNumber">The version number this document represents.</param>
/// <param name="StartNodeId">The node id execution begins at.</param>
/// <param name="Nodes">The complete node set.</param>
/// <param name="Edges">The complete edge set.</param>
public sealed record GraphDocumentDto(
    string WorkflowId,
    int VersionNumber,
    string StartNodeId,
    List<GraphNodeDto> Nodes,
    List<GraphEdgeDto> Edges);
