// File: GraphDocumentMapper.cs
// Pure Domain <-> Dtos conversion for the graph document, per the project
// structure convention's Mapping/ folder. This exists as its own static class
// (rather than constructors/methods on the types themselves) so neither Domain nor
// Dtos needs to know about the other's shape directly - Domain stays framework-free
// and Dtos stays a flat serialization shape.

using System.Collections.Generic;
using System.Linq;
using AgentPlatform.Skeleton.Application.Dtos;
using AgentPlatform.Skeleton.Domain.Entities;

namespace AgentPlatform.Skeleton.Application.Mapping;

/// <summary>Converts between the wire-shaped <see cref="GraphDocumentDto"/> and the validated Domain <see cref="WorkflowGraphDocument"/>.</summary>
public static class GraphDocumentMapper
{
    /// <summary>Converts a validated Domain graph into its flat wire shape.</summary>
    /// <param name="graph">The Domain graph to convert.</param>
    /// <returns>An equivalent <see cref="GraphDocumentDto"/>, safe to JSON-serialize.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Project each Domain GraphNode into a GraphNodeDto, copying its
    ///    Properties dictionary so the Dto owns an independent mutable copy.
    /// 2. Project each Domain GraphEdge into a GraphEdgeDto.
    /// 3. Assemble the top-level GraphDocumentDto from the graph's identity
    ///    fields plus the two projected lists.
    /// </remarks>
    public static GraphDocumentDto ToDto(WorkflowGraphDocument graph)
    {
        var nodeDtos = graph.Nodes
            .Select(n => new GraphNodeDto(n.NodeId, n.NodeType, n.DisplayName, new Dictionary<string, string>(n.Properties)))
            .ToList();

        var edgeDtos = graph.Edges
            .Select(e => new GraphEdgeDto(e.EdgeId, e.FromNodeId, e.ToNodeId, e.ConditionType))
            .ToList();

        return new GraphDocumentDto(graph.WorkflowId, graph.VersionNumber, graph.StartNodeId, nodeDtos, edgeDtos);
    }

    /// <summary>Converts a flat wire-shaped graph document back into a validated Domain graph.</summary>
    /// <param name="dto">The wire-shaped graph document to convert.</param>
    /// <returns>A validated <see cref="WorkflowGraphDocument"/>.</returns>
    /// <exception cref="Domain.Exceptions.WorkflowGraphValidationException">
    /// Thrown by the <see cref="WorkflowGraphDocument"/> constructor if <paramref name="dto"/> does not describe a well-formed graph.
    /// </exception>
    /// <remarks>
    /// Steps:
    /// 1. Reconstruct each GraphNode from its Dto (this also re-validates each
    ///    node's own id/type, catching corruption introduced anywhere between
    ///    the original ToDto call and this one - e.g. a bad round-trip through
    ///    storage).
    /// 2. Reconstruct each GraphEdge from its Dto.
    /// 3. Hand both lists to the WorkflowGraphDocument constructor, which
    ///    performs the full structural validation (duplicate ids, dangling
    ///    edges, missing start node) in one place.
    /// </remarks>
    public static WorkflowGraphDocument ToDomain(GraphDocumentDto dto)
    {
        var nodes = dto.Nodes
            .Select(n => new GraphNode(n.NodeId, n.NodeType, n.DisplayName, n.Properties))
            .ToList();

        var edges = dto.Edges
            .Select(e => new GraphEdge(e.EdgeId, e.FromNodeId, e.ToNodeId, e.ConditionType))
            .ToList();

        return new WorkflowGraphDocument(dto.WorkflowId, dto.VersionNumber, dto.StartNodeId, nodes, edges);
    }
}
