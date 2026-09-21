// File: GraphDocumentHttpResponse.cs
// Wire-level response DTO for the "fetch the promoted graph" endpoint - the shape a Runner (once
// build-agent-runner-executor lands) or Studio's preview pane consumes.

namespace AgentPlatform.WorkflowRegistry.Api.Contracts;

/// <summary>Response body for a fetched graph document.</summary>
public sealed class GraphDocumentHttpResponse
{
    /// <summary>See <see cref="Domain.Entities.WorkflowGraphDocument.StartNodeId"/>.</summary>
    public string StartNodeId { get; set; } = string.Empty;

    /// <summary>Every node in the graph.</summary>
    public List<GraphNodeHttpDto> Nodes { get; set; } = new();

    /// <summary>Every edge in the graph.</summary>
    public List<GraphEdgeHttpDto> Edges { get; set; } = new();
}
