// File: WorkflowVersionEndpoints.cs
// Read endpoints (history, one version, head, promotion overview) and the restore action behind
// Studio's Versions and Promote panels. All run behind TenantResolutionMiddleware; the store
// resolves the workflow through the tenant filter before touching any child row, so a workflow or
// version id from another tenant is indistinguishable from a missing one (404 either way).
// Registered from MapWorkflowDefinitionEndpoints so Program.cs needs no change. Reads need
// workflows.view and restore needs workflows.author (RequirePermission).

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WorkflowRegistry.Api.Audit;
using AgentPlatform.WorkflowRegistry.Api.Auth;
using AgentPlatform.WorkflowRegistry.Api.Contracts;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Api.Endpoints;

/// <summary>Maps the version-history, restore and promotion-overview endpoints.</summary>
public static class WorkflowVersionEndpoints
{
    /// <summary>Registers this endpoint group.</summary>
    /// <param name="app">The route builder to map onto.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static IEndpointRouteBuilder MapWorkflowVersionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/workflows/{workflowId:guid}/versions", ListAsync).RequirePermission(RegistryPermissions.View).RequireProjectAccess();
        app.MapGet("/api/v1/workflows/{workflowId:guid}/versions/head", GetHeadAsync).RequirePermission(RegistryPermissions.View).RequireProjectAccess();
        app.MapGet("/api/v1/workflows/{workflowId:guid}/versions/{versionId:guid}", GetAsync).RequirePermission(RegistryPermissions.View).RequireProjectAccess();
        app.MapPost("/api/v1/workflows/{workflowId:guid}/versions/{versionId:guid}/restore", RestoreAsync).Audited(RegistryAuditEventTypes.VersionRestored).RequirePermission(RegistryPermissions.Author).RequireProjectAccess();
        app.MapGet("/api/v1/workflows/{workflowId:guid}/promotions", GetPromotionOverviewAsync).RequirePermission(RegistryPermissions.View).RequireProjectAccess();
        app.MapGet("/api/v1/workflows/{workflowId:guid}/versions/{versionId:guid}/promotion-check", GetPromotionCheckAsync).RequirePermission(RegistryPermissions.View).RequireProjectAccess();
        return app;
    }

    /// <summary>Handles <c>GET /versions</c>: newest first. 200, or 404 if the workflow is not visible.</summary>
    private static async Task<IResult> ListAsync(Guid workflowId, IWorkflowVersionCatalog catalog)
    {
        try
        {
            var versions = await catalog.ListVersionsAsync(new WorkflowId(workflowId)).ConfigureAwait(false);
            return Results.Ok(versions.Select(ToDto).ToList());
        }
        catch (WorkflowNotFoundException)
        {
            return Results.NotFound();
        }
    }

    /// <summary>Handles <c>GET /versions/head</c>: the newest version of any status with its graph; 204 if none saved yet.</summary>
    private static async Task<IResult> GetHeadAsync(Guid workflowId, IWorkflowVersionCatalog catalog)
    {
        try
        {
            var head = await catalog.GetHeadAsync(new WorkflowId(workflowId)).ConfigureAwait(false);
            return head is null ? Results.NoContent() : Results.Ok(ToDetailDto(head));
        }
        catch (WorkflowNotFoundException)
        {
            return Results.NotFound();
        }
    }

    /// <summary>Handles <c>GET /versions/{versionId}</c>: one version with its graph; 404 if either id is not visible.</summary>
    private static async Task<IResult> GetAsync(Guid workflowId, Guid versionId, IWorkflowVersionCatalog catalog)
    {
        try
        {
            var detail = await catalog.GetVersionAsync(new WorkflowId(workflowId), new WorkflowVersionId(versionId)).ConfigureAwait(false);
            return Results.Ok(ToDetailDto(detail));
        }
        catch (Exception ex) when (ex is WorkflowNotFoundException or WorkflowVersionNotFoundException)
        {
            return Results.NotFound();
        }
    }

    /// <summary>
    /// Handles <c>POST /versions/{versionId}/restore</c>: copies that version's graph into a NEW draft
    /// version authored by the caller (from claims) and returns it. 401 without a user claim; 404 if
    /// not visible; 422 if the stored graph no longer passes validation.
    /// </summary>
    private static async Task<IResult> RestoreAsync(Guid workflowId, Guid versionId, HttpContext http, IWorkflowVersionCatalog catalog)
    {
        if (!CallerIdentity.TryGetUserId(http.User, out var author))
        {
            return Results.Unauthorized();
        }

        try
        {
            var restored = await catalog.RestoreVersionAsync(new WorkflowId(workflowId), new WorkflowVersionId(versionId), author).ConfigureAwait(false);
            return Results.Ok(ToDetailDto(restored));
        }
        catch (Exception ex) when (ex is WorkflowNotFoundException or WorkflowVersionNotFoundException)
        {
            return Results.NotFound();
        }
        catch (WorkflowGraphValidationException ex)
        {
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status422UnprocessableEntity);
        }
    }

    /// <summary>Handles <c>GET /promotions</c>: live version and review rule per environment, and recent history.</summary>
    private static async Task<IResult> GetPromotionOverviewAsync(Guid workflowId, IWorkflowVersionCatalog catalog)
    {
        try
        {
            var overview = await catalog.GetPromotionOverviewAsync(new WorkflowId(workflowId)).ConfigureAwait(false);
            return Results.Ok(new PromotionOverviewHttpResponse(
                overview.Environments.Select(e => new EnvironmentPromotionHttpDto(e.Environment, e.VersionId, e.VersionNumber, e.PromotedAtUtc, e.RequiresSeparateApprover)).ToList(),
                overview.History.Select(h => new PromotionHistoryHttpDto(
                    h.Action, h.Environment, h.FromVersionNumber, h.ToVersionNumber, h.PerformedBy, h.PerformedByDisplayName, h.PerformedAtUtc)).ToList()));
        }
        catch (WorkflowNotFoundException)
        {
            return Results.NotFound();
        }
    }

    /// <summary>Handles <c>GET .../promotion-check</c>: what the Promote panel shows before anyone clicks. Promotion enforces the same check regardless.</summary>
    /// <param name="workflowId">The workflow, from the route.</param>
    /// <param name="versionId">The version, from the route.</param>
    /// <param name="catalog">The injected catalog.</param>
    /// <returns>200 with the blocking issues and credential scopes; 404 if the workflow or version isn't visible.</returns>
    private static async Task<IResult> GetPromotionCheckAsync(Guid workflowId, Guid versionId, IWorkflowVersionCatalog catalog)
    {
        try
        {
            return Results.Ok(await catalog.GetPromotionCheckAsync(new WorkflowId(workflowId), new WorkflowVersionId(versionId)).ConfigureAwait(false));
        }
        catch (WorkflowNotFoundException)
        {
            return Results.NotFound();
        }
        catch (WorkflowVersionNotFoundException)
        {
            return Results.NotFound();
        }
    }

    /// <summary>Maps a version summary to its wire DTO.</summary>
    private static WorkflowVersionSummaryHttpDto ToDto(WorkflowVersionSummary s) =>
        new(s.VersionId, s.VersionNumber, s.Status, s.AuthorId, s.AuthorDisplayName, s.CreatedAtUtc, s.Environments, s.IsHead);

    /// <summary>Maps a version detail (summary + graph) to its wire DTO.</summary>
    private static WorkflowVersionDetailHttpResponse ToDetailDto(WorkflowVersionDetail d) => new()
    {
        Version = ToDto(d.Summary),
        Graph = ToGraphDto(d.Graph),
    };

    /// <summary>Maps a Domain graph document to the shared graph wire DTO.</summary>
    private static GraphDocumentHttpResponse ToGraphDto(WorkflowGraphDocument graph) => new()
    {
        StartNodeId = graph.StartNodeId,
        Nodes = graph.Nodes.Select(n => new GraphNodeHttpDto
        {
            NodeId = n.NodeId,
            NodeType = n.NodeType,
            DisplayName = n.DisplayName,
            Properties = n.Properties.ToDictionary(kv => kv.Key, kv => kv.Value),
        }).ToList(),
        Edges = graph.Edges.Select(e => new GraphEdgeHttpDto
        {
            EdgeId = e.EdgeId,
            FromNodeId = e.FromNodeId,
            ToNodeId = e.ToNodeId,
            ConditionType = e.ConditionType,
        }).ToList(),
    };
}
