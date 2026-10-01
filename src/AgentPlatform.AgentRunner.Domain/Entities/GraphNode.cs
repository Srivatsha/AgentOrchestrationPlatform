// File: GraphNode.cs
// This component's own copy of the graph-node shape build-walking-skeleton and
// build-workflow-registry both already established identically (see those components' own
// GraphNode.cs headers for the "no shared kernel yet" rationale this project inherits - Domain
// takes zero ProjectReferences, so it cannot import either of those components' Domain
// assemblies). NodeType stays a plain string so adding a new executable node type never touches
// this type or the interpreter's core loop (OCP) - only INodeExecutorRegistry gains one more
// registration.

using System.Collections.ObjectModel;

namespace AgentPlatform.AgentRunner.Domain.Entities;

/// <summary>
/// A single node in a <see cref="WorkflowGraphDocument"/>: an identity, a node-type
/// discriminator an <c>INodeExecutor</c> matches against, and a bag of node-type-specific
/// configuration.
/// </summary>
public sealed class GraphNode
{
    /// <summary>The node's identifier, unique within its owning <see cref="WorkflowGraphDocument"/>.</summary>
    public string NodeId { get; }

    /// <summary>The discriminator an <c>INodeExecutor</c> matches against via <c>CanHandle</c>.</summary>
    public string NodeType { get; }

    /// <summary>A short, human-readable label for diagnostics - not used for execution logic.</summary>
    public string DisplayName { get; }

    /// <summary>Node-type-specific configuration, opaque to the graph model itself.</summary>
    public IReadOnlyDictionary<string, string> Properties { get; }

    /// <summary>
    /// Constructs a node, validating the identity fields eagerly so a malformed node can never
    /// enter a graph in the first place.
    /// </summary>
    /// <param name="nodeId">Non-empty, unique-within-graph identifier.</param>
    /// <param name="nodeType">Non-empty discriminator string (e.g. "toolkit.action", "terminal").</param>
    /// <param name="displayName">Human-readable label; falls back to <paramref name="nodeId"/> if blank.</param>
    /// <param name="properties">Node-type-specific configuration; may be empty, never null.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="nodeId"/> or <paramref name="nodeType"/> is null/whitespace.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Reject a blank id or type outright - these are the two fields every other part of the
    ///    interpreter indexes by.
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
