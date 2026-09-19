// File: WorkflowGraphDocument.cs
// The aggregate root of the graph model: the JSON-serializable-shaped document that
// registry.WorkflowVersions.GraphDocument stores as NVARCHAR(MAX) in the real data
// model (see data-model-specification.md §4.2). This type is deliberately the only
// way to obtain a validated graph - its constructor is where "is this graph well
// formed" is decided once, so every other piece of code that walks a
// WorkflowGraphDocument (the Application graph-walking service, the Infrastructure
// orchestrator) can assume the invariants already hold instead of re-checking them.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using AgentPlatform.Skeleton.Domain.Exceptions;

namespace AgentPlatform.Skeleton.Domain.Entities;

/// <summary>
/// A versioned, validated workflow graph: a set of nodes, the directed conditional
/// edges between them, and the id of the node execution starts from.
/// </summary>
/// <remarks>
/// This mirrors the shape of <c>registry.WorkflowVersions.GraphDocument</c> from
/// the data model spec closely enough for a generic interpreter to walk it, without
/// pulling in the full Workflow Registry schema (tenancy, promotion, triggers) that
/// belongs to a later chunk. <c>WorkflowId</c>/<c>VersionNumber</c> here are just
/// enough identity to correlate a run back to "which graph produced it."
/// </remarks>
public sealed class WorkflowGraphDocument
{
    private readonly Dictionary<string, GraphNode> _nodesById;
    private readonly ILookup<string, GraphEdge> _edgesByFromNodeId;

    /// <summary>The workflow this graph document is a version of.</summary>
    public string WorkflowId { get; }

    /// <summary>The version number of this graph document within its workflow.</summary>
    public int VersionNumber { get; }

    /// <summary>The node id execution begins at.</summary>
    public string StartNodeId { get; }

    /// <summary>All nodes in the graph, in the order they were supplied.</summary>
    public IReadOnlyList<GraphNode> Nodes { get; }

    /// <summary>All edges in the graph, in the order they were supplied.</summary>
    public IReadOnlyList<GraphEdge> Edges { get; }

    /// <summary>
    /// Builds and validates a workflow graph document from its constituent nodes and edges.
    /// </summary>
    /// <param name="workflowId">Non-empty id of the owning workflow.</param>
    /// <param name="versionNumber">The version number this document represents; must be positive.</param>
    /// <param name="startNodeId">Non-empty id of the node the interpreter must begin at.</param>
    /// <param name="nodes">The complete node set; must be non-empty and contain no duplicate <c>NodeId</c>.</param>
    /// <param name="edges">The complete edge set; every endpoint must reference a node in <paramref name="nodes"/>.</param>
    /// <exception cref="WorkflowGraphValidationException">
    /// Thrown when the graph is structurally unsound: no nodes, a duplicate node id,
    /// a start node that doesn't exist, or an edge referencing a missing node.
    /// </exception>
    /// <remarks>
    /// Steps:
    /// 1. Reject an empty node list outright - a graph with nothing to execute is
    ///    never valid, regardless of what a caller intended.
    /// 2. Index nodes by id, rejecting a duplicate id immediately (two nodes
    ///    claiming the same identity would make edge resolution ambiguous).
    /// 3. Confirm StartNodeId resolves to a real node - this is the one node the
    ///    interpreter is guaranteed to be able to look up without a prior edge.
    /// 4. Walk every edge and confirm both FromNodeId and ToNodeId resolve to real
    ///    nodes - a dangling edge would otherwise only surface as a crash deep
    ///    inside the interpreter's traversal, far from where the bad data came from.
    /// 5. Group edges by FromNodeId into a lookup so GetOutgoingEdges is O(1)
    ///    amortized rather than a linear scan on every interpreter step.
    /// </remarks>
    public WorkflowGraphDocument(
        string workflowId,
        int versionNumber,
        string startNodeId,
        IReadOnlyList<GraphNode> nodes,
        IReadOnlyList<GraphEdge> edges)
    {
        if (string.IsNullOrWhiteSpace(workflowId))
        {
            throw new ArgumentException("Workflow id must not be null or blank.", nameof(workflowId));
        }

        if (nodes is null || nodes.Count == 0)
        {
            throw new WorkflowGraphValidationException("A workflow graph document must contain at least one node.");
        }

        if (string.IsNullOrWhiteSpace(startNodeId))
        {
            throw new WorkflowGraphValidationException("A workflow graph document must declare a start node id.");
        }

        var nodesById = new Dictionary<string, GraphNode>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            if (!nodesById.TryAdd(node.NodeId, node))
            {
                throw new WorkflowGraphValidationException($"Duplicate node id '{node.NodeId}' in workflow graph document.");
            }
        }

        if (!nodesById.ContainsKey(startNodeId))
        {
            throw new WorkflowGraphValidationException($"Start node id '{startNodeId}' does not match any node in the graph.");
        }

        var edgeList = edges is null ? new List<GraphEdge>() : edges.ToList();
        foreach (var edge in edgeList)
        {
            if (!nodesById.ContainsKey(edge.FromNodeId))
            {
                throw new WorkflowGraphValidationException($"Edge '{edge.EdgeId}' references unknown from-node '{edge.FromNodeId}'.");
            }

            if (!nodesById.ContainsKey(edge.ToNodeId))
            {
                throw new WorkflowGraphValidationException($"Edge '{edge.EdgeId}' references unknown to-node '{edge.ToNodeId}'.");
            }
        }

        WorkflowId = workflowId;
        VersionNumber = versionNumber;
        StartNodeId = startNodeId;
        Nodes = new ReadOnlyCollection<GraphNode>(nodes.ToList());
        Edges = new ReadOnlyCollection<GraphEdge>(edgeList);

        _nodesById = nodesById;
        _edgesByFromNodeId = edgeList.ToLookup(e => e.FromNodeId, StringComparer.Ordinal);
    }

    /// <summary>Looks up a node by id.</summary>
    /// <param name="nodeId">The node id to resolve.</param>
    /// <returns>The matching <see cref="GraphNode"/>.</returns>
    /// <exception cref="WorkflowGraphValidationException">Thrown when no node with that id exists.</exception>
    public GraphNode GetNode(string nodeId)
    {
        if (_nodesById.TryGetValue(nodeId, out var node))
        {
            return node;
        }

        throw new WorkflowGraphValidationException($"No node with id '{nodeId}' exists in this graph.");
    }

    /// <summary>Returns every edge leaving the given node, in declaration order.</summary>
    /// <param name="nodeId">The source node id.</param>
    /// <returns>Zero or more outgoing edges; empty for a terminal node.</returns>
    public IReadOnlyList<GraphEdge> GetOutgoingEdges(string nodeId) => _edgesByFromNodeId[nodeId].ToList();

    /// <summary>Convenience accessor for the node execution begins at.</summary>
    /// <returns>The start <see cref="GraphNode"/>.</returns>
    public GraphNode GetStartNode() => GetNode(StartNodeId);
}
