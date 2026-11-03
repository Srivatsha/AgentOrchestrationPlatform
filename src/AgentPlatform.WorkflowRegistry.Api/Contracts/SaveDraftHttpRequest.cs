// File: SaveDraftHttpRequest.cs
// Wire-level request DTO for POST /api/v1/workflows/{workflowId}/versions/draft. Mapped to/from
// Application types at the Api boundary - a Domain entity or Application model is never
// serialized directly over the wire, per the Project structure convention.

using System.Text.Json.Serialization;
using AgentPlatform.WorkflowRegistry.Domain.Enums;

namespace AgentPlatform.WorkflowRegistry.Api.Contracts;

/// <summary>Request body for saving a new draft version.</summary>
public sealed class SaveDraftHttpRequest
{
    /// <summary>
    /// Retained only so older clients that still send it keep deserializing. IGNORED: the author is
    /// always the caller's validated "sub" claim, since a body-supplied author would let a caller
    /// pose as someone else and defeat maker-checker.
    /// </summary>
    public Guid AuthorId { get; set; }

    /// <summary>
    /// Optional optimistic-concurrency token: the version id the editor loaded or last saved.
    /// When present and a newer version exists, the save is refused with 409. Omit to save unconditionally.
    /// </summary>
    public Guid? BaseVersionId { get; set; }

    /// <summary>The id of the node execution should begin at.</summary>
    public string StartNodeId { get; set; } = string.Empty;

    /// <summary>Every node in the graph.</summary>
    public List<GraphNodeHttpDto> Nodes { get; set; } = new();

    /// <summary>Every edge in the graph.</summary>
    public List<GraphEdgeHttpDto> Edges { get; set; } = new();
}

/// <summary>Wire shape of one graph node.</summary>
public sealed class GraphNodeHttpDto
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

/// <summary>Wire shape of one graph edge.</summary>
public sealed class GraphEdgeHttpDto
{
    /// <summary>See <see cref="Domain.Entities.GraphEdge.EdgeId"/>.</summary>
    public string EdgeId { get; set; } = string.Empty;

    /// <summary>See <see cref="Domain.Entities.GraphEdge.FromNodeId"/>.</summary>
    public string FromNodeId { get; set; } = string.Empty;

    /// <summary>See <see cref="Domain.Entities.GraphEdge.ToNodeId"/>.</summary>
    public string ToNodeId { get; set; } = string.Empty;

    /// <summary>See <see cref="Domain.Entities.GraphEdge.ConditionType"/>.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public EdgeConditionType ConditionType { get; set; }
}
