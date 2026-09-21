// File: GraphDocumentJsonMapper.cs
// Converts between the JSON string registry.WorkflowVersions.GraphDocument persists and Domain's
// WorkflowGraphDocument object graph. Kept in Application/Mapping (not Domain, which takes no
// serialization dependency, and not Infrastructure, which would otherwise be the only place that
// knows the wire shape a Studio/Console client must also agree on) - the same placement
// build-walking-skeleton's own GraphDocumentMapper established for the identical kind of
// conversion. System.Text.Json ships in the net8.0 shared framework, so no PackageReference is
// needed for this file's only dependency.

using System.Text.Json;
using System.Text.Json.Serialization;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;

namespace AgentPlatform.WorkflowRegistry.Application.Mapping;

/// <summary>Converts a <see cref="WorkflowGraphDocument"/> to and from its persisted JSON form.</summary>
public static class GraphDocumentJsonMapper
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = false
    };

    /// <summary>
    /// Serializes a validated graph document to the canonical JSON string that will be persisted
    /// as <c>registry.WorkflowVersions.GraphDocument</c> and hashed by
    /// <see cref="Domain.ValueObjects.ContentHash.Compute"/>.
    /// </summary>
    /// <param name="graph">The graph document to serialize.</param>
    /// <returns>The canonical JSON string.</returns>
    public static string ToJson(WorkflowGraphDocument graph)
    {
        var dto = new GraphDocumentDto
        {
            StartNodeId = graph.StartNodeId,
            Nodes = graph.Nodes.Select(n => new GraphNodeDto
            {
                NodeId = n.NodeId,
                NodeType = n.NodeType,
                DisplayName = n.DisplayName,
                Properties = n.Properties.ToDictionary(kv => kv.Key, kv => kv.Value)
            }).ToList(),
            Edges = graph.Edges.Select(e => new GraphEdgeDto
            {
                EdgeId = e.EdgeId,
                FromNodeId = e.FromNodeId,
                ToNodeId = e.ToNodeId,
                ConditionType = e.ConditionType
            }).ToList()
        };

        return JsonSerializer.Serialize(dto, Options);
    }

    /// <summary>
    /// Parses a persisted <c>GraphDocument</c> JSON string back into a structurally-validated
    /// <see cref="WorkflowGraphDocument"/>.
    /// </summary>
    /// <param name="json">The JSON string read from <c>registry.WorkflowVersions.GraphDocument</c>.</param>
    /// <returns>The parsed, validated <see cref="WorkflowGraphDocument"/>.</returns>
    /// <exception cref="Domain.Exceptions.WorkflowGraphValidationException">Thrown when the parsed
    /// shape fails Domain's own structural validation (see <see cref="WorkflowGraphDocument"/>'s
    /// constructor) - a row that somehow persisted invalid JSON is treated the same as an invalid
    /// incoming graph, never silently accepted.</exception>
    /// <exception cref="JsonException">Thrown when <paramref name="json"/> is not well-formed JSON
    /// or does not match the expected shape.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Deserialize into the wire-shaped DTO.
    /// 2. Reconstruct Domain GraphNode/GraphEdge instances from the DTO's plain fields.
    /// 3. Hand them to WorkflowGraphDocument's constructor, which re-validates structure - a
    ///    round trip through this mapper can never bypass the same invariants a fresh save does.
    /// </remarks>
    public static WorkflowGraphDocument FromJson(string json)
    {
        var dto = JsonSerializer.Deserialize<GraphDocumentDto>(json, Options)
            ?? throw new JsonException("Graph document JSON deserialized to null.");

        var nodes = dto.Nodes.Select(n => new GraphNode(n.NodeId, n.NodeType, n.DisplayName, n.Properties)).ToList();
        var edges = dto.Edges.Select(e => new GraphEdge(e.EdgeId, e.FromNodeId, e.ToNodeId, e.ConditionType)).ToList();

        return new WorkflowGraphDocument(dto.StartNodeId, nodes, edges);
    }

    /// <summary>The wire-shaped JSON DTO for a whole graph document.</summary>
    private sealed class GraphDocumentDto
    {
        /// <summary>See <see cref="WorkflowGraphDocument.StartNodeId"/>.</summary>
        public string StartNodeId { get; set; } = string.Empty;

        /// <summary>See <see cref="WorkflowGraphDocument.Nodes"/>.</summary>
        public List<GraphNodeDto> Nodes { get; set; } = new();

        /// <summary>See <see cref="WorkflowGraphDocument.Edges"/>.</summary>
        public List<GraphEdgeDto> Edges { get; set; } = new();
    }

    /// <summary>The wire-shaped JSON DTO for one graph node.</summary>
    private sealed class GraphNodeDto
    {
        /// <summary>See <see cref="Domain.Entities.GraphNode.NodeId"/>.</summary>
        public string NodeId { get; set; } = string.Empty;

        /// <summary>See <see cref="Domain.Entities.GraphNode.NodeType"/>.</summary>
        public string NodeType { get; set; } = string.Empty;

        /// <summary>See <see cref="Domain.Entities.GraphNode.DisplayName"/>.</summary>
        public string? DisplayName { get; set; }

        /// <summary>See <see cref="Domain.Entities.GraphNode.Properties"/>.</summary>
        public Dictionary<string, string> Properties { get; set; } = new();
    }

    /// <summary>The wire-shaped JSON DTO for one graph edge.</summary>
    private sealed class GraphEdgeDto
    {
        /// <summary>See <see cref="Domain.Entities.GraphEdge.EdgeId"/>.</summary>
        public string EdgeId { get; set; } = string.Empty;

        /// <summary>See <see cref="Domain.Entities.GraphEdge.FromNodeId"/>.</summary>
        public string FromNodeId { get; set; } = string.Empty;

        /// <summary>See <see cref="Domain.Entities.GraphEdge.ToNodeId"/>.</summary>
        public string ToNodeId { get; set; } = string.Empty;

        /// <summary>See <see cref="Domain.Entities.GraphEdge.ConditionType"/>.</summary>
        public EdgeConditionType ConditionType { get; set; }
    }
}
