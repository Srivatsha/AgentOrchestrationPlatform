// File: WorkflowDefinitionEndpoints.cs
// Minimal API endpoints over IWorkflowDefinitionStore - the only way Studio or the Web API
// Gateway may reach registry.WorkflowDefinitions/WorkflowVersions, per this component's Do-not
// list ("Do not let Studio or the Web API write directly to registry.* tables - they call this
// service's API"). Every endpoint here runs behind TenantResolutionMiddleware (wired in
// Program.cs), so IWorkflowDefinitionStore's implementation can rely on
// ITenantContextAccessor.Current being populated. Every route also carries a permission policy
// (RequirePermission): reads need workflows.view, create/update/save-draft/delete need workflows.author.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WorkflowRegistry.Api.Audit;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Api.Auth;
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
        app.MapPost("/api/v1/workflows", CreateAsync).Audited(RegistryAuditEventTypes.WorkflowCreated).RequirePermission(RegistryPermissions.Author);
        app.MapGet("/api/v1/workflows", ListAsync).RequirePermission(RegistryPermissions.View);
        app.MapGet("/api/v1/workflows/{workflowId:guid}", GetAsync).RequirePermission(RegistryPermissions.View).RequireProjectAccess();
        app.MapPut("/api/v1/workflows/{workflowId:guid}", UpdateAsync).Audited(RegistryAuditEventTypes.WorkflowUpdated).RequirePermission(RegistryPermissions.Author).RequireProjectAccess();
        app.MapDelete("/api/v1/workflows/{workflowId:guid}", DeleteAsync).Audited(RegistryAuditEventTypes.WorkflowDeleted).RequirePermission(RegistryPermissions.Author).RequireProjectAccess();
        app.MapPost("/api/v1/workflows/{workflowId:guid}/versions/draft", SaveDraftAsync).Audited(RegistryAuditEventTypes.VersionSaved).RequirePermission(RegistryPermissions.Author).RequireProjectAccess();
        app.MapGet("/api/v1/workflows/{workflowId:guid}/versions/draft", GetLatestDraftGraphAsync).RequirePermission(RegistryPermissions.View).RequireProjectAccess();
        app.MapGet("/api/v1/workflows/{workflowId:guid}/promoted", GetPromotedGraphAsync).RequirePermission(RegistryPermissions.View).RequireProjectAccess();
        app.MapWorkflowVersionEndpoints();
        app.MapReleaseOverviewEndpoints();

        return app;
    }

    /// <summary>
    /// Added 2026-10-30 (flat project scoping): handles <c>POST /api/v1/workflows</c> - creates a
    /// brand-new, empty workflow definition. Previously there was no way to create one at all; a
    /// Console "+ New workflow" action calls this before Studio opens the (empty) graph to author.
    /// </summary>
    /// <param name="request">Name and optional description/project. Its <c>CreatedBy</c> field is
    /// accepted for wire compatibility but ignored - the creator is the validated caller, the same
    /// rule save-draft/promote/rollback already apply via <see cref="CallerIdentity"/>; a
    /// body-supplied creator would let any caller attribute a workflow to someone else.</param>
    /// <param name="http">The request context, for the validated caller identity.</param>
    /// <param name="store">The injected <see cref="IWorkflowDefinitionStore"/>.</param>
    /// <returns>201 with the new workflow's id; 401 with no valid caller; 409 if the name is already taken in this project (or among workflows with no project).</returns>
    private static async Task<IResult> CreateAsync(
        CreateWorkflowHttpRequest request, HttpContext http, IWorkflowDefinitionStore store, IProjectAccessPolicy policy, ITenantContextAccessor tenant)
    {
        if (!CallerIdentity.TryGetUserId(http.User, out var creator))
        {
            return Results.Unauthorized();
        }

        // Project membership: authoring into a project needs access to it. The policy re-checks the project belongs to the
        // caller's tenant, so a missing, foreign-tenant or not-a-member project id all return the same 404.
        if (request.ProjectId is { } targetProject
            && !await policy.CanAccessProjectAsync(tenant.Current.Value, creator.Value, targetProject, http.RequestAborted).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        try
        {
            var workflowId = await store.CreateAsync(request.Name, request.Description, request.ProjectId, creator).ConfigureAwait(false);
            return Results.Created($"/api/v1/workflows/{workflowId.Value}", new CreateWorkflowHttpResponse(workflowId.Value));
        }
        catch (WorkflowNameAlreadyExistsException)
        {
            // Generic on purpose (unchanged wording and code): the clash can only be inside the caller's own project (or among
            // workflows with no project), but the answer stays fixed so it never echoes the name or any id.
            return Results.Conflict(new { error = WorkflowNameAlreadyExistsException.PublicMessage, code = WorkflowNameAlreadyExistsException.ErrorCode });
        }
    }

    /// <summary>
    /// Added 2026-11-01 (show workflow's real name instead of its raw id in Studio): handles
    /// <c>GET /api/v1/workflows/{workflowId}</c> - looks up one workflow definition's own summary.
    /// Lighter than <c>ListAsync</c> for the single-workflow case Studio's toolbar needs when the
    /// open workflow's owning project isn't known/selected (so the full project-scoped list
    /// StudioResourcesPanel.tsx already fetches doesn't necessarily include it).
    /// </summary>
    /// <param name="workflowId">The workflow, from the route.</param>
    /// <param name="store">The injected <see cref="IWorkflowDefinitionStore"/>.</param>
    /// <returns>200 with the summary; 404 if the workflow isn't visible to this tenant.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the summary through the tenant-filtered store (a miss is 404; RequireProjectAccess already gated the route).
    /// 2. Resolve the project's name through IProjectReader, released only if the caller's scope allows the project.
    /// 3. Return the summary with ProjectName (null for a workflow with no project).
    /// </remarks>
    private static async Task<IResult> GetAsync(
        Guid workflowId, HttpContext http, IWorkflowDefinitionStore store, IProjectAccessPolicy policy, IProjectReader projects, ITenantContextAccessor tenant)
    {
        var summary = await store.GetAsync(new WorkflowId(workflowId)).ConfigureAwait(false);
        if (summary is null)
        {
            return Results.NotFound();
        }

        var names = await ResolveNamesAsync(http, policy, projects, tenant, new Guid?[] { summary.ProjectId }).ConfigureAwait(false);
        return Results.Ok(new WorkflowSummaryHttpDto(summary.WorkflowId, summary.Name, summary.Description, summary.ProjectId, summary.CreatedAtUtc, ProjectNameResolver.NameOf(names, summary.ProjectId)));
    }

    /// <summary>
    /// Resolves the display names of the given projects for the calling user, releasing only the names of projects
    /// the caller's access scope allows (an unresolvable caller gets none).
    /// </summary>
    /// <param name="http">The request, for the validated caller.</param>
    /// <param name="policy">The single project-access policy.</param>
    /// <param name="projects">The project reader.</param>
    /// <param name="tenant">The validated tenant context.</param>
    /// <param name="projectIds">The project ids to name.</param>
    /// <returns>A map from project id to name.</returns>
    private static async Task<IReadOnlyDictionary<Guid, string>> ResolveNamesAsync(
        HttpContext http, IProjectAccessPolicy policy, IProjectReader projects, ITenantContextAccessor tenant, IEnumerable<Guid?> projectIds)
    {
        if (!CallerIdentity.TryGetUserId(http.User, out var caller))
        {
            return new Dictionary<Guid, string>();
        }

        var scope = await policy.GetAccessScopeAsync(tenant.Current.Value, caller.Value, http.RequestAborted).ConfigureAwait(false);
        return await ProjectNameResolver.ResolveAsync(projects, scope, projectIds).ConfigureAwait(false);
    }

    /// <summary>
    /// Added 2026-11-01 (Edit Workflow UX gap): handles
    /// <c>PUT /api/v1/workflows/{workflowId}</c> - renames a workflow definition and/or replaces
    /// its description in place.
    /// </summary>
    /// <param name="workflowId">The workflow, from the route.</param>
    /// <param name="request">The new name/description.</param>
    /// <param name="store">The injected <see cref="IWorkflowDefinitionStore"/>.</param>
    /// <returns>204 on success; 404 if the workflow isn't visible to this tenant; 409 if the new
    /// name is already taken by a different workflow in the same project (or among workflows with no project).</returns>
    private static async Task<IResult> UpdateAsync(Guid workflowId, UpdateWorkflowHttpRequest request, IWorkflowDefinitionStore store)
    {
        try
        {
            await store.UpdateAsync(new WorkflowId(workflowId), request.Name, request.Description).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (WorkflowNotFoundException)
        {
            return Results.NotFound();
        }
        catch (WorkflowNameAlreadyExistsException)
        {
            // Generic on purpose (unchanged wording and code); the rename never moves the workflow, so the clash is inside its own project.
            return Results.Conflict(new { error = WorkflowNameAlreadyExistsException.PublicMessage, code = WorkflowNameAlreadyExistsException.ErrorCode });
        }
    }

    /// <summary>
    /// Handles <c>DELETE /api/v1/workflows/{workflowId}</c>. See
    /// <see cref="IWorkflowDefinitionStore.DeleteAsync"/> for what deletion does and keeps.
    /// </summary>
    /// <param name="workflowId">The workflow, from the route.</param>
    /// <param name="http">The request context, for the validated caller recorded as the deleter.</param>
    /// <param name="store">The injected <see cref="IWorkflowDefinitionStore"/>.</param>
    /// <returns>204 on success; 401 with no valid caller; 404 if the workflow isn't visible to this
    /// tenant or is already deleted.</returns>
    private static async Task<IResult> DeleteAsync(Guid workflowId, HttpContext http, IWorkflowDefinitionStore store)
    {
        if (!CallerIdentity.TryGetUserId(http.User, out var caller))
        {
            return Results.Unauthorized();
        }

        try
        {
            await store.DeleteAsync(new WorkflowId(workflowId), caller).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (WorkflowNotFoundException)
        {
            return Results.NotFound();
        }
    }

    /// <summary>
    /// Added 2026-10-30 (flat project scoping): handles <c>GET /api/v1/workflows?projectId=</c> -
    /// lists workflow definitions for the current tenant, optionally narrowed to one project.
    /// Backs a Project's "Workflows" tab.
    /// </summary>
    /// <param name="projectId">Optional project filter, from the query string.</param>
    /// <param name="store">The injected <see cref="IWorkflowDefinitionStore"/>.</param>
    private static async Task<IResult> ListAsync(
        Guid? projectId, HttpContext http, IWorkflowDefinitionStore store, IProjectAccessPolicy policy, IProjectReader projects, ITenantContextAccessor tenant)
    {
        if (!CallerIdentity.TryGetUserId(http.User, out var caller))
        {
            return Results.Unauthorized();
        }

        // Project membership: filtered in the query; a project filter the caller cannot reach yields an empty list, like an unknown project.
        // Names repeat across projects now, so each row also carries its project's name (only for a project the scope allows).
        var scope = await policy.GetAccessScopeAsync(tenant.Current.Value, caller.Value, http.RequestAborted).ConfigureAwait(false);
        var summaries = await store.ListAsync(projectId, scope.Unrestricted ? null : scope.ProjectIds).ConfigureAwait(false);
        var names = await ProjectNameResolver.ResolveAsync(projects, scope, summaries.Select(s => s.ProjectId)).ConfigureAwait(false);
        var response = summaries.Select(s => new WorkflowSummaryHttpDto(s.WorkflowId, s.Name, s.Description, s.ProjectId, s.CreatedAtUtc, ProjectNameResolver.NameOf(names, s.ProjectId))).ToList();
        return Results.Ok(response);
    }

    /// <summary>
    /// Handles <c>POST /api/v1/workflows/{workflowId}/versions/draft</c>.
    /// </summary>
    /// <param name="workflowId">The workflow, from the route.</param>
    /// <param name="request">The draft graph document, and optionally the base version id.</param>
    /// <param name="http">The request context; the author comes from its validated claims.</param>
    /// <param name="store">The injected <see cref="IWorkflowDefinitionStore"/>.</param>
    /// <returns>200 with the saved (or no-op pre-existing) version id; 401 without a user claim;
    /// 404 if the workflow isn't visible to the current tenant; 409 if a newer version exists than
    /// <c>baseVersionId</c>; 422 if the graph fails structural validation.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Map the wire-shaped request into Domain's GraphNode/GraphEdge/WorkflowGraphDocument -
    ///    construction itself is the first validation pass (Domain's own invariants).
    /// 2. Call IWorkflowDefinitionStore.SaveDraftAsync, which re-validates server-side regardless.
    /// 3. Translate the specific Domain exceptions this call can throw into the matching HTTP
    ///    status, rather than letting them surface as an unstructured 500.
    /// </remarks>
    private static async Task<IResult> SaveDraftAsync(Guid workflowId, SaveDraftHttpRequest request, HttpContext http, IWorkflowDefinitionStore store)
    {
        // The author is the validated caller, never request.AuthorId (see that property's remarks).
        if (!CallerIdentity.TryGetUserId(http.User, out var author))
        {
            return Results.Unauthorized();
        }

        try
        {
            var nodes = request.Nodes.Select(n => new GraphNode(n.NodeId, n.NodeType, n.DisplayName, n.Properties)).ToList();
            var edges = request.Edges.Select(e => new GraphEdge(e.EdgeId, e.FromNodeId, e.ToNodeId, e.ConditionType)).ToList();
            var graph = new WorkflowGraphDocument(request.StartNodeId, nodes, edges);

            WorkflowVersionId? baseVersion = request.BaseVersionId is { } b && b != Guid.Empty ? new WorkflowVersionId(b) : null;
            var versionId = await store.SaveDraftAsync(new WorkflowId(workflowId), graph, author, baseVersion).ConfigureAwait(false);

            return Results.Ok(new { workflowVersionId = versionId.Value });
        }
        catch (WorkflowNotFoundException)
        {
            return Results.NotFound();
        }
        catch (WorkflowVersionConflictException ex)
        {
            // ProblemDetails (with a "title") so the Console's ApiError carries the message; the
            // extensions tell the client where the head is now without a second round trip.
            return Results.Problem(
                title: ex.Message,
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = "VERSION_CONFLICT",
                    ["currentHeadVersionId"] = ex.CurrentHeadVersionId,
                    ["currentHeadVersionNumber"] = ex.CurrentHeadVersionNumber,
                });
        }
        catch (WorkflowGraphValidationException ex)
        {
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status422UnprocessableEntity);
        }
    }

    /// <summary>
    /// Added 2026-10-30 (Workflow Studio UX pass): handles
    /// <c>GET /api/v1/workflows/{workflowId}/versions/draft</c> - reads back the current draft
    /// graph, if one has ever been saved. See <see cref="IWorkflowDefinitionStore.GetLatestDraftGraphAsync"/>
    /// for why this previously did not exist at all.
    /// </summary>
    /// <param name="workflowId">The workflow, from the route.</param>
    /// <param name="store">The injected <see cref="IWorkflowDefinitionStore"/>.</param>
    /// <returns>200 with the latest draft graph; 204 (no body) if this workflow has never had a
    /// draft saved; 404 if the workflow isn't visible to the current tenant.</returns>
    private static async Task<IResult> GetLatestDraftGraphAsync(Guid workflowId, IWorkflowDefinitionStore store)
    {
        try
        {
            var graph = await store.GetLatestDraftGraphAsync(new WorkflowId(workflowId)).ConfigureAwait(false);
            if (graph is null)
            {
                return Results.NoContent();
            }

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
