// File: GraphDocumentMapper.cs
// Converts between Domain's validated WorkflowGraphDocument and the flat GraphDocumentDto that
// actually crosses the DTF activity boundary - ported from build-walking-skeleton's own identical
// mapper (ToDomain re-validates via WorkflowGraphDocument's constructor on every call, so a round
// trip through this mapper can never bypass the graph's own invariants).

using AgentPlatform.AgentRunner.Application.Dtos;
using AgentPlatform.AgentRunner.Domain.Entities;

namespace AgentPlatform.AgentRunner.Application.Mapping;

/// <summary>Converts a <see cref="WorkflowGraphDocument"/> to and from its flat, DTF-activity-friendly DTO shape.</summary>
public static class GraphDocumentMapper
{
    /// <summary>Flattens a validated graph document into its wire-shaped DTO.</summary>
    /// <param name="graph">The graph document to flatten.</param>
    /// <returns>The equivalent <see cref="GraphDocumentDto"/>.</returns>
    public static GraphDocumentDto ToDto(WorkflowGraphDocument graph) => new(
        graph.StartNodeId,
        graph.Nodes.Select(n => new GraphNodeDto(n.NodeId, n.NodeType, n.DisplayName, n.Properties.ToDictionary(kv => kv.Key, kv => kv.Value))).ToList(),
        graph.Edges.Select(e => new GraphEdgeDto(e.EdgeId, e.FromNodeId, e.ToNodeId, e.ConditionType)).ToList());

    /// <summary>Reconstructs and re-validates a graph document from its wire-shaped DTO.</summary>
    /// <param name="dto">The DTO to reconstruct from.</param>
    /// <returns>A freshly validated <see cref="WorkflowGraphDocument"/>.</returns>
    /// <exception cref="Domain.Exceptions.WorkflowGraphValidationException">Thrown when <paramref name="dto"/>'s shape fails Domain's own structural validation.</exception>
    public static WorkflowGraphDocument ToDomain(GraphDocumentDto dto)
    {
        var nodes = dto.Nodes.Select(n => new GraphNode(n.NodeId, n.NodeType, n.DisplayName, n.Properties)).ToList();
        var edges = dto.Edges.Select(e => new GraphEdge(e.EdgeId, e.FromNodeId, e.ToNodeId, e.ConditionType)).ToList();
        return new WorkflowGraphDocument(dto.StartNodeId, nodes, edges);
    }
}
