// File: ReleaseOverviewEndpoints.cs
// The read-only tenant-wide release overview behind the Console's Release > Environments list. Runs
// behind TenantResolutionMiddleware like every Registry route, so the reader sees only the caller's
// tenant; no tenant id is ever taken from the request. Requires workflows.view (RequirePermission). Registered from MapWorkflowDefinitionEndpoints. The literal segment
// "release-overview" cannot collide with /workflows/{workflowId:guid} because that route is guid-constrained.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Api.Auth;
using AgentPlatform.WorkflowRegistry.Api.Contracts;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;

namespace AgentPlatform.WorkflowRegistry.Api.Endpoints;

/// <summary>Maps the release-overview endpoint.</summary>
public static class ReleaseOverviewEndpoints
{
    /// <summary>Registers this endpoint group.</summary>
    /// <param name="app">The route builder to map onto.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static IEndpointRouteBuilder MapReleaseOverviewEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/workflows/release-overview", GetAsync).RequirePermission(RegistryPermissions.View);
        return app;
    }

    /// <summary>Handles <c>GET /release-overview?projectId=&amp;pageSize=&amp;cursor=</c>.</summary>
    /// <param name="projectId">Optional project filter.</param>
    /// <param name="pageSize">Optional page size, clamped server-side.</param>
    /// <param name="cursor">Cursor from the previous page's <c>nextCursor</c>.</param>
    /// <param name="reader">The injected reader.</param>
    /// <returns>200 with the page; 400 if the cursor is not one this endpoint issued.</returns>
    private static async Task<IResult> GetAsync(
        Guid? projectId, int? pageSize, string? cursor, HttpContext http, IReleaseOverviewReader reader, IProjectAccessPolicy policy, IProjectReader projects, ITenantContextAccessor tenant)
    {
        if (!CallerIdentity.TryGetUserId(http.User, out var caller))
        {
            return Results.Unauthorized();
        }

        try
        {
            // Project membership: filtered in the query (paging stays correct); a project the caller cannot reach yields an empty page.
            var scope = await policy.GetAccessScopeAsync(tenant.Current.Value, caller.Value, http.RequestAborted).ConfigureAwait(false);
            var page = await reader.GetPageAsync(projectId, pageSize, cursor, scope.Unrestricted ? null : scope.ProjectIds).ConfigureAwait(false);
            // Names repeat across projects now, so each row names its project (only for a project the caller's scope allows).
            var names = await ProjectNameResolver.ResolveAsync(projects, scope, page.Items.Select(i => i.ProjectId)).ConfigureAwait(false);
            return Results.Ok(ToDto(page, names));
        }
        catch (ArgumentException)
        {
            return Results.Problem(title: "The cursor is not valid.", statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>Maps the Application page to its wire DTO.</summary>
    /// <param name="page">The page to map.</param>
    /// <param name="projectNames">Optional map from project id to the name released to this caller; a missing entry leaves ProjectName null.</param>
    public static ReleaseOverviewHttpResponse ToDto(ReleaseOverviewPage page, IReadOnlyDictionary<Guid, string>? projectNames = null) => new(
        page.Environments,
        page.Items.Select(i => new ReleaseWorkflowHttpDto(
            i.WorkflowId,
            i.Name,
            i.ProjectId,
            i.LatestDraft is null ? null : new ReleaseDraftHttpDto(i.LatestDraft.VersionId, i.LatestDraft.VersionNumber, i.LatestDraft.CreatedAtUtc, i.LatestDraft.AuthorId, i.LatestDraft.AuthorDisplayName),
            i.Environments.Select(e => new ReleaseEnvironmentHttpDto(e.Environment, e.VersionId, e.VersionNumber, e.PromotedAtUtc, e.PromotedBy, e.PromotedByDisplayName, e.DraftAheadOfLive)).ToList(),
            projectNames is null ? null : ProjectNameResolver.NameOf(projectNames, i.ProjectId))).ToList(),
        page.NextCursor);
}
