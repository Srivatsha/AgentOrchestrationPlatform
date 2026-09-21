// File: GraphNode.cs
// One node in a workflow graph document. Deliberately the same shape as
// AgentPlatform.Skeleton.Domain.Entities.GraphNode (build-walking-skeleton's generic
// interpreter): both types describe the same registry.WorkflowVersions.GraphDocument JSON shape,
// but no shared kernel exists yet for either component to reference instead of its own copy (the
// same situation build-observability-library's ledger entry documents for its own local TenantId
// value type). NodeType stays a plain string, not an enum, so a new executable node type never
// requires touching this component's Domain or its structural validator - only the Agent
// Runner/Executor's own INodeExecutor registry cares what a given NodeType actually does.

using System.Collections.ObjectModel;

namespace AgentPlatform.WorkflowRegistry.Domain.Entities;

/// <summary>
/// A single node in a <see cref="WorkflowGraphDocument"/>: an identity, a node-type
/// discriminator opaque to this component, and a bag of node-type-specific configuration.
/// </summary>
public sealed class GraphNode
{
    /// <summary>The node's identifier, unique within its owning <see cref="WorkflowGraphDocument"/>.</summary>
    public string NodeId { get; }

    /// <summary>The discriminator the Agent Runner/Executor resolves an executor by - opaque to
    /// this component, which only validates structure, never node semantics.</summary>
    public string NodeType { get; }

    /// <summary>A short, human-readable label for diagnostics/Studio display - not used for validation.</summary>
    public string DisplayName { get; }

    /// <summary>Node-type-specific configuration, opaque to the graph model itself.</summary>
    public IReadOnlyDictionary<string, string> Properties { get; }

    /// <summary>
    /// Constructs a node, validating the identity fields eagerly so a malformed node can never
    /// enter a graph document in the first place.
    /// </summary>
    /// <param name="nodeId">Non-empty, unique-within-graph identifier.</param>
    /// <param name="nodeType">Non-empty discriminator string (e.g. "http.action", "terminal").</param>
    /// <param name="displayName">Human-readable label; falls back to <paramref name="nodeId"/> if blank.</param>
    /// <param name="properties">Node-type-specific configuration; may be empty, never null.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="nodeId"/> or
    /// <paramref name="nodeType"/> is null/whitespace.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Reject a blank id or type outright - these are the two fields the structural validator
    ///    and every downstream consumer index by.
    /// 2. Default DisplayName to NodeId when the caller doesn't supply one.
    /// 3. Copy Properties into a read-only wrapper so a caller mutating their own dictionary
    ///    after construction can't silently change this node's config.
    /// </remarks>
    public GraphNode(string nodeId, string nodeType, string? displayName, IReadOnlyDictionary<string, string>? properties)
    {
        if (string.IsNullOrWhiteSpace(nodeId))
        {
            throw new ArgumentException("Node id must not be null or blank.", nameof(nodeId));
        }

        if (string.IsNullOrWhiteSpace(nodeType))
        {
            throw new ArgumentException("Node type must not be null or blank.", nameof(nodeType));
        }

        NodeId = nodeId;
        NodeType = nodeType;
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? nodeId : displayName;
        Properties = new ReadOnlyDictionary<string, string>(
            properties is null ? new Dictionary<string, string>() : properties.ToDictionary(kv => kv.Key, kv => kv.Value));
    }

    /// <summary>Reads one property by key, or <c>null</c> if it isn't set.</summary>
    /// <param name="key">The property name to look up.</param>
    /// <returns>The property's string value, or <c>null</c> when absent.</returns>
    public string? GetPropertyOrDefault(string key) => Properties.TryGetValue(key, out var value) ? value : null;
}
