// File: ProjectAccessFilter.cs
// The Registry API's enforcement of the project-membership rule (owner decision 2026-11-12): a user may view,
// author or promote a workflow only when they are a member of its project or a tenant Admin. Personas
// (RequirePermission) still decide WHAT a caller may do; this endpoint filter decides WHICH workflows, using the
// single shared IProjectAccessPolicy.
//
// It runs after authorization on every route that addresses a workflow ({workflowId}) or a version ({versionId}).
// Tenant comes from the validated tenant context, the user from the validated token - never a request value.
// A missing workflow, a workflow of another tenant and a workflow in a project the caller is not a member of all
// return the identical empty 404, so existence in another project is never revealed. A workflow with no
// project ("no project") keeps today's behaviour: any caller holding the persona permission may reach it.

namespace AgentPlatform.WorkflowRegistry.Api.Auth;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

/// <summary>Endpoint filter that hides workflows in projects the caller cannot reach.</summary>
public sealed class ProjectAccessFilter : IEndpointFilter
{
    private readonly IWorkflowProjectLookup _lookup;
    private readonly IProjectAccessPolicy _policy;
    private readonly ITenantContextAccessor _tenant;
    private readonly ILogger<ProjectAccessFilter> _logger;

    /// <summary>Creates the filter.</summary>
    /// <param name="lookup">Resolves a workflow's or version's project.</param>
    /// <param name="policy">The single project-access policy.</param>
    /// <param name="tenant">The validated tenant context.</param>
    /// <param name="logger">Logger for denials.</param>
    public ProjectAccessFilter(IWorkflowProjectLookup lookup, IProjectAccessPolicy policy, ITenantContextAccessor tenant, ILogger<ProjectAccessFilter> logger)
    {
        _lookup = lookup;
        _policy = policy;
        _tenant = tenant;
        _logger = logger;
    }

    /// <summary>Applies the project-membership rule before the endpoint runs.</summary>
    /// <param name="context">The endpoint invocation context.</param>
    /// <param name="next">The rest of the pipeline.</param>
    /// <returns>401 without a valid subject, the identical 404 when the workflow is missing or hidden, otherwise the endpoint's result.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the caller from the validated token; without a valid subject return 401.
    /// 2. Resolve the project from the route's workflowId, or, on the promote route, from its versionId.
    /// 3. Missing -> 404. No project -> allowed. Otherwise ask the policy; not allowed -> the same 404 (logged).
    /// </remarks>
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (!CallerIdentity.TryGetUserId(http.User, out var userId))
        {
            return Results.Unauthorized();
        }

        var routes = http.Request.RouteValues;
        WorkflowProjectRef project;
        if (routes.TryGetValue("workflowId", out var wf) && Guid.TryParse(wf?.ToString(), out var workflowId))
        {
            project = await _lookup.OfWorkflowAsync(new WorkflowId(workflowId), http.RequestAborted).ConfigureAwait(false);
        }
        else if (routes.TryGetValue("versionId", out var ver) && Guid.TryParse(ver?.ToString(), out var versionId))
        {
            project = await _lookup.OfVersionAsync(new WorkflowVersionId(versionId), http.RequestAborted).ConfigureAwait(false);
        }
        else
        {
            return await next(context).ConfigureAwait(false);
        }

        if (!project.Exists)
        {
            return Results.NotFound();
        }

        if (project.ProjectId is { } projectId
            && !await _policy.CanAccessProjectAsync(_tenant.Current.Value, userId.Value, projectId, http.RequestAborted).ConfigureAwait(false))
        {
            _logger.LogWarning(
                "Registry access denied: user {UserId} is not a member of project {ProjectId} (tenant {TenantId}); answered 404.",
                userId.Value, projectId, _tenant.Current.Value);
            return Results.NotFound();
        }

        return await next(context).ConfigureAwait(false);
    }
}

/// <summary>Registration helper for <see cref="ProjectAccessFilter"/>.</summary>
public static class ProjectAccessFilterExtensions
{
    /// <summary>Gates the route by project membership.</summary>
    /// <typeparam name="TBuilder">The endpoint convention builder type.</typeparam>
    /// <param name="builder">The route builder.</param>
    /// <returns>The same builder.</returns>
    public static TBuilder RequireProjectAccess<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter<TBuilder, ProjectAccessFilter>();
}

/// <summary>Adapter giving the Projects access policy the canonical database permission checker.</summary>
public sealed class ProjectsPermissionCheckerAdapter : AgentPlatform.ProjectsService.Application.Interfaces.IPermissionChecker
{
    private readonly AgentPlatform.IdentityAccess.Application.Interfaces.IPermissionChecker _real;

    /// <summary>Creates the adapter.</summary>
    /// <param name="real">The IdentityAccess permission checker (database personas).</param>
    public ProjectsPermissionCheckerAdapter(AgentPlatform.IdentityAccess.Application.Interfaces.IPermissionChecker real) => _real = real;

    /// <inheritdoc/>
    public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) =>
        _real.HasPermissionAsync(tenantId, userId, permissionCode);
}
