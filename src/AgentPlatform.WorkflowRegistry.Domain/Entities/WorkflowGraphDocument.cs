// File: WorkflowGraphDocument.cs
// The aggregate this whole component exists to version, promote, and trigger runs of - the
// object registry.WorkflowVersions.GraphDocument stores as NVARCHAR(MAX) JSON (see
// Application/Mapping/GraphDocumentJsonMapper.cs for the JSON <-> Domain conversion, kept out of
// Domain per the Project structure convention - Domain takes no serialization dependency).
//
// This constructor is where "is this graph well formed" is decided once - the server-side
// structural validation IWorkflowDefinitionStore.SaveDraftAsync's own doc comment requires
// ("never trust the client-side validation alone") is built directly on this type: a
// WorkflowGraphDocument simply cannot exist in an invalid shape, so everything downstream
// (Application's IGraphStructuralValidator, and eventually the Agent Runner/Executor) can assume
// the invariants already hold.

using System.Collections.ObjectModel;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;

namespace AgentPlatform.WorkflowRegistry.Domain.Entities;

/// <summary>
/// A structurally-validated workflow graph: a set of nodes, the directed conditional edges
/// between them, and the id of the node execution starts from.
/// </summary>
public sealed class WorkflowGraphDocument
{
    /// <summary>Nodes indexed by id, for O(1) <see cref="GetNode"/> lookups.</summary>
    private readonly Dictionary<string, GraphNode> _nodesById;

    /// <summary>Edges grouped by their source node id, for O(1) amortized <see cref="GetOutgoingEdges"/> lookups.</summary>
    private readonly ILookup<string, GraphEdge> _edgesByFromNodeId;

    /// <summary>The node id execution begins at.</summary>
    public string StartNodeId { get; }

    /// <summary>All nodes in the graph, in the order they were supplied.</summary>
    public IReadOnlyList<GraphNode> Nodes { get; }

    /// <summary>All edges in the graph, in the order they were supplied.</summary>
    public IReadOnlyList<GraphEdge> Edges { get; }

    /// <summary>
    /// Builds and structurally validates a workflow graph document from its constituent nodes and edges.
    /// </summary>
    /// <param name="startNodeId">Non-empty id of the node the interpreter must begin at.</param>
    /// <param name="nodes">The complete node set; must be non-empty and contain no duplicate <c>NodeId</c>.</param>
    /// <param name="edges">The complete edge set; every endpoint must reference a node in <paramref name="nodes"/>.</param>
    /// <exception cref="WorkflowGraphValidationException">
    /// Thrown when the graph is structurally unsound: no nodes, a duplicate node id, a start node
    /// that doesn't exist, an edge referencing a missing node, or a node unreachable from the
    /// start node.
    /// </exception>
    /// <remarks>
    /// Steps:
    /// 1. Reject an empty node list outright - a graph with nothing to execute is never valid.
    /// 2. Index nodes by id, rejecting a duplicate id immediately.
    /// 3. Confirm StartNodeId resolves to a real node.
    /// 4. Walk every edge and confirm both FromNodeId and ToNodeId resolve to real nodes.
    /// 5. Group edges by FromNodeId for O(1) amortized outgoing-edge lookups.
    /// 6. Breadth-first traverse from StartNodeId following edges and confirm every declared
    ///    node is reachable - an unreachable node can never execute, and is far more likely a
    ///    mistake (an orphaned copy-paste, a forgotten edge) than an intentional dead node, so
    ///    this component rejects it at save time rather than letting a Runner discover it later.
    /// </remarks>
    public WorkflowGraphDocument(string startNodeId, IReadOnlyList<GraphNode> nodes, IReadOnlyList<GraphEdge> edges)
    {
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

        var edgesByFromNodeId = edgeList.ToLookup(e => e.FromNodeId, StringComparer.Ordinal);

        var reachable = new HashSet<string>(StringComparer.Ordinal) { startNodeId };
        var queue = new Queue<string>();
        queue.Enqueue(startNodeId);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var edge in edgesByFromNodeId[current])
            {
                if (reachable.Add(edge.ToNodeId))
                {
                    queue.Enqueue(edge.ToNodeId);
                }
            }
        }

        var unreachable = nodesById.Keys.Where(id => !reachable.Contains(id)).ToList();
        if (unreachable.Count > 0)
        {
            throw new WorkflowGraphValidationException(
                $"The following node(s) are unreachable from start node '{startNodeId}': {string.Join(", ", unreachable)}.");
        }

        StartNodeId = startNodeId;
        Nodes = new ReadOnlyCollection<GraphNode>(nodes.ToList());
        Edges = new ReadOnlyCollection<GraphEdge>(edgeList);

        _nodesById = nodesById;
        _edgesByFromNodeId = edgesByFromNodeId;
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
}
