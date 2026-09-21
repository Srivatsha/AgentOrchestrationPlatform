// File: WorkflowDefinitionEndpoints.cs
// Minimal API endpoints over IWorkflowDefinitionStore - the only way Studio or the Web API
// Gateway may reach registry.WorkflowDefinitions/WorkflowVersions, per this component's Do-not
// list ("Do not let Studio or the Web API write directly to registry.* tables - they call this
// service's API"). Every endpoint here runs behind TenantResolutionMiddleware (wired in
// Program.cs), so IWorkflowDefinitionStore's implementation can rely on
// ITenantContextAccessor.Current being populated.

using AgentPlatform.WorkflowRegistry.Api.Contracts;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
// See PromotionEndpoints.cs's header comment for why this alias is needed.
using EnvironmentName = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.EnvironmentName;

namespace AgentPlatform.WorkflowRegistry.Api.Endpoints;

/// <summary>Maps the draft-save and promoted-graph-read HTTP endpoints.</summary>
public static class WorkflowDefinitionEndpoints
{
    /// <summary>
    /// Registers this endpoint group against the application's route builder.
    /// </summary>
    /// <param name="app">The application to map endpoints onto.</param>
    /// <returns>The same <paramref name="app"/>, for chaining.</returns>
    public static IEndpointRouteBuilder MapWorkflowDefinitionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/workflows/{workflowId:guid}/versions/draft", SaveDraftAsync);
        app.MapGet("/api/v1/workflows/{workflowId:guid}/promoted", GetPromotedGraphAsync);

        return app;
    }

    /// <summary>
    /// Handles <c>POST /api/v1/workflows/{workflowId}/versions/draft</c>.
    /// </summary>
    /// <param name="workflowId">The workflow, from the route.</param>
    /// <param name="request">The draft graph document and its author.</param>
    /// <param name="store">The injected <see cref="IWorkflowDefinitionStore"/>.</param>
    /// <returns>200 with the saved (or no-op pre-existing) version id; 404 if the workflow isn't
    /// visible to the current tenant; 422 if the graph fails structural validation.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Map the wire-shaped request into Domain's GraphNode/GraphEdge/WorkflowGraphDocument -
    ///    construction itself is the first validation pass (Domain's own invariants).
    /// 2. Call IWorkflowDefinitionStore.SaveDraftAsync, which re-validates server-side regardless.
    /// 3. Translate the specific Domain exceptions this call can throw into the matching HTTP
    ///    status, rather than letting them surface as an unstructured 500.
    /// </remarks>
    private static async Task<IResult> SaveDraftAsync(Guid workflowId, SaveDraftHttpRequest request, IWorkflowDefinitionStore store)
    {
        try
        {
            var nodes = request.Nodes.Select(n => new GraphNode(n.NodeId, n.NodeType, n.DisplayName, n.Properties)).ToList();
            var edges = request.Edges.Select(e => new GraphEdge(e.EdgeId, e.FromNodeId, e.ToNodeId, e.ConditionType)).ToList();
            var graph = new WorkflowGraphDocument(request.StartNodeId, nodes, edges);

            var versionId = await store.SaveDraftAsync(new WorkflowId(workflowId), graph, new UserId(request.AuthorId)).ConfigureAwait(false);

            return Results.Ok(new { workflowVersionId = versionId.Value });
        }
        catch (WorkflowNotFoundException)
        {
            return Results.NotFound();
        }
        catch (WorkflowGraphValidationException ex)
        {
            return Results.UnprocessableEntity(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Handles <c>GET /api/v1/workflows/{workflowId}/promoted?environment=Prod</c>.
    /// </summary>
    /// <param name="workflowId">The workflow, from the route.</param>
    /// <param name="environment">The environment query parameter.</param>
    /// <param name="store">The injected <see cref="IWorkflowDefinitionStore"/>.</param>
    /// <returns>200 with the promoted graph; 404 if the workflow or its promotion in that
    /// environment isn't found; 400 for an invalid environment name.</returns>
    private static async Task<IResult> GetPromotedGraphAsync(Guid workflowId, string environment, IWorkflowDefinitionStore store)
    {
        EnvironmentName env;
        try
        {
            env = new EnvironmentName(environment);
        }
        catch (ArgumentException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        try
        {
            var graph = await store.GetPromotedGraphAsync(new WorkflowId(workflowId), env).ConfigureAwait(false);

            var response = new GraphDocumentHttpResponse
            {
                StartNodeId = graph.StartNodeId,
                Nodes = graph.Nodes.Select(n => new GraphNodeHttpDto
                {
                    NodeId = n.NodeId,
                    NodeType = n.NodeType,
                    DisplayName = n.DisplayName,
                    Properties = n.Properties.ToDictionary(kv => kv.Key, kv => kv.Value)
                }).ToList(),
                Edges = graph.Edges.Select(e => new GraphEdgeHttpDto
                {
                    EdgeId = e.EdgeId,
                    FromNodeId = e.FromNodeId,
                    ToNodeId = e.ToNodeId,
                    ConditionType = e.ConditionType
                }).ToList()
            };

            return Results.Ok(response);
        }
        catch (WorkflowNotFoundException)
        {
            return Results.NotFound();
        }
        catch (PromotedGraphNotFoundException)
        {
            return Results.NotFound();
        }
    }
}
