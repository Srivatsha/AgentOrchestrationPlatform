// File: GraphNode.cs
// One node in a workflow graph. This is a small, deliberately dumb data holder -
// the "what should this node do" behavior lives in Application's INodeExecutor
// implementations (resolved by NodeType at execution time), not here. Domain's
// job for a node is just to hold its identity and typed-but-opaque configuration
// (Properties) in a shape the interpreter can walk generically, per the "generic
// interpreter" requirement - GraphNode never grows a node-type-specific subclass.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace AgentPlatform.Skeleton.Domain.Entities;

/// <summary>
/// A single node in a <see cref="WorkflowGraphDocument"/>: an identity, a node-type
/// discriminator the interpreter uses to resolve the right executor, and a bag of
/// node-type-specific configuration.
/// </summary>
/// <remarks>
/// <para>
/// <c>NodeType</c> is a plain string (not an enum) on purpose: per the Open/Closed
/// requirement on the Agent Runner/Executor component, adding a new node type must
/// never require touching this Domain type or the interpreter's core loop - only
/// registering one more <c>INodeExecutor</c> implementation that answers
/// <c>CanHandle(nodeType)</c> for the new string.
/// </para>
/// <para>
/// <c>Properties</c> is intentionally <see cref="IReadOnlyDictionary{TKey,TValue}"/>
/// of string to string - the smallest JSON-safe shape that lets each executor
/// deserialize its own strongly-typed options without Domain needing to know what
/// those options are for every node type that will ever exist.
/// </para>
/// </remarks>
public sealed class GraphNode
{
    /// <summary>The node's identifier, unique within its owning <see cref="WorkflowGraphDocument"/>.</summary>
    public string NodeId { get; }

    /// <summary>The discriminator an <c>INodeExecutor</c> matches against via <c>CanHandle</c>.</summary>
    public string NodeType { get; }

    /// <summary>A short, human-readable label for diagnostics/UI - not used for execution logic.</summary>
    public string DisplayName { get; }

    /// <summary>Node-type-specific configuration, opaque to the graph model itself.</summary>
    public IReadOnlyDictionary<string, string> Properties { get; }

    /// <summary>
    /// Constructs a node, validating the identity fields eagerly so a malformed
    /// node can never enter a graph in the first place.
    /// </summary>
    /// <param name="nodeId">Non-empty, unique-within-graph identifier.</param>
    /// <param name="nodeType">Non-empty discriminator string (e.g. "http.action", "terminal").</param>
    /// <param name="displayName">Human-readable label; falls back to <paramref name="nodeId"/> if blank.</param>
    /// <param name="properties">Node-type-specific configuration; may be empty, never null.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="nodeId"/> or <paramref name="nodeType"/> is null/whitespace.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Reject a blank id or type outright - these are the two fields every other
    ///    part of the interpreter indexes by, so letting a blank one through would
    ///    surface as a confusing lookup failure much later instead of here.
    /// 2. Default DisplayName to NodeId when the caller doesn't supply one, so
    ///    diagnostics always have something readable to print.
    /// 3. Copy Properties into a read-only wrapper so a caller mutating their own
    ///    dictionary after construction can't silently change this node's config.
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
