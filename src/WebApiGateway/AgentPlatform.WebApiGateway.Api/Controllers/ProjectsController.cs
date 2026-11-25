// File: ProjectsController.cs
// Route authorization (build-platform-api-consolidation): every write declares the SAME permission code the service checks inside (defence in depth; the service check stays). Reads stay authenticated-only because no *.view code exists and the service scopes what each member sees.
// Added 2026-10-29 (Tier 5, build-console-orchestrator-modules). Translates HTTP <-> the real
// Projects Service (Tier 4) calls only - every actual authorization check (projects.manage) is
// enforced inside IProjectService/IProjectMembershipService themselves, not here; this controller
// just resolves the tenant and maps domain exceptions to HTTP status codes, mirroring
// RunsController.cs's own established shape. Returns the Application-layer DTOs directly as JSON
// (no separate wire-Contracts layer) - a deliberate simplification over RunsController's own
// Contracts/ split, reasonable for a first pass over five new, not-yet-externally-published routes.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.ProjectsService.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for the Projects module: list/create/archive projects and manage membership.</summary>
[ApiController]
[Route("api/v1/projects")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class ProjectsController : ControllerBase
{
    private readonly IProjectReader _reader;
    private readonly IProjectStatsReader _stats;
    private readonly IProjectService _service;
    private readonly IProjectMembershipService _membership;
    /// <summary>Added 2026-10-30 (flat project scoping), for <see cref="GetMetrics"/> only.</summary>
    private readonly IPlatformMetricsService _metrics;
    private readonly CallerProjectAccess _projectAccess;
    private readonly IProjectAccessPolicy _policy;
    /// <summary>Added 2026-10-30 (flat project scoping), for <see cref="GetMetrics"/> only.</summary>
    private readonly ITenantContextAccessor _tenantContext;

    /// <summary>Creates the controller.</summary>
    public ProjectsController(
        IProjectReader reader,
        IProjectService service,
        IProjectMembershipService membership,
        IPlatformMetricsService metrics,
        ITenantContextAccessor tenantContext,
        CallerProjectAccess projectAccess,
        IProjectAccessPolicy policy,
        IProjectStatsReader stats)
    {
        _stats = stats;
        _reader = reader;
        _service = service;
        _membership = membership;
        _metrics = metrics;
        _projectAccess = projectAccess;
        _policy = policy;
        _tenantContext = tenantContext;
    }

    /// <summary>Lists the projects the caller may reach (active by default, or <c>status=archived</c>), each with workflowCount, memberCount, runs7d and status.</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status = null)
    {
        // Project membership: a non-Admin sees only the projects they are a member of, filtered in the query.
        if (string.Equals(status, "archived", StringComparison.OrdinalIgnoreCase))
        {
            // Archived projects can be restored only by an Admin or an owner, so only those are listed: all of them for
            // an Admin, otherwise the archived projects the caller owns.
            var scope = await _projectAccess.IsAdministratorAsync(HttpContext.RequestAborted).ConfigureAwait(false)
                ? AgentPlatform.ProjectsService.Application.Models.ProjectAccessScope.All()
                : AgentPlatform.ProjectsService.Application.Models.ProjectAccessScope.Only(
                    _projectAccess.UserId is { } userId
                        ? await _policy.ListOwnedProjectIdsAsync(_tenantContext.Current.Value, userId, HttpContext.RequestAborted).ConfigureAwait(false)
                        : Array.Empty<Guid>());
            return Ok(await WithStatsAsync(await _reader.ListAsync(scope, archived: true).ConfigureAwait(false)).ConfigureAwait(false));
        }

        if (status is not null && !string.Equals(status, "active", StringComparison.OrdinalIgnoreCase))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The status filter must be 'active' or 'archived'.");
        }

        var memberScope = await _projectAccess.GetScopeAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        return Ok(await WithStatsAsync(await _reader.ListAsync(memberScope, archived: false).ConfigureAwait(false)).ConfigureAwait(false));
    }

    /// <summary>Adds workflow, member and 7-day run counts to the projects the caller may already see.</summary>
    /// <param name="projects">The projects the access scope allowed (the only rows that are returned).</param>
    /// <returns>The same projects, in the same order, with their counts.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the tenant's per-project counts in one set-based round trip (tenant from the validated context, never a parameter).
    /// 2. Attach counts to the already access-filtered rows only; counts of projects the caller cannot reach are never returned.
    /// </remarks>
    private async Task<IReadOnlyList<ProjectListItemHttpResponse>> WithStatsAsync(IReadOnlyList<AgentPlatform.ProjectsService.Application.Models.ProjectSummary> projects)
    {
        if (projects.Count == 0)
        {
            return Array.Empty<ProjectListItemHttpResponse>();
        }

        var stats = await _stats.GetForTenantAsync(_tenantContext.Current.Value, DateTime.UtcNow.AddDays(-7), HttpContext.RequestAborted).ConfigureAwait(false);
        return projects.Select(p => ProjectListItemHttpResponse.From(p, stats)).ToList();
    }

    /// <summary>Creates a project. Requires <c>projects.manage</c>, enforced by IProjectService itself.</summary>
    [Audited(GatewayAuditEventTypes.ProjectCreated)]
    [HttpPost]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageProjects)]
    public async Task<IActionResult> Create([FromBody] CreateProjectRequest request)
    {
        try
        {
            var projectId = await _service.CreateAsync(request.Name, request.Description).ConfigureAwait(false);
            return Created($"/api/v1/projects/{projectId}", new { projectId });
        }
        catch (ProjectAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (ProjectNameAlreadyExistsException)
        {
            return NameNotAvailable();
        }
    }

    /// <summary>
    /// Added 2026-11-01 (Edit Project UX gap): renames a project and/or replaces its description.
    /// Requires <c>projects.manage</c>, enforced by IProjectService itself.
    /// </summary>
    [Audited(GatewayAuditEventTypes.ProjectUpdated)]
    [HttpPut("{projectId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageProjects)]
    public async Task<IActionResult> Update(Guid projectId, [FromBody] UpdateProjectRequest request)
    {
        try
        {
            await _service.UpdateAsync(projectId, request.Name, request.Description).ConfigureAwait(false);
            return NoContent();
        }
        catch (ProjectAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (ProjectNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (ProjectNameAlreadyExistsException)
        {
            return NameNotAvailable();
        }
    }

    /// <summary>Archives a project (soft, idempotent). Requires <c>projects.manage</c>.</summary>
    [Audited(GatewayAuditEventTypes.ProjectArchived)]
    [HttpPost("{projectId:guid}/archive")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageProjects)]
    public async Task<IActionResult> Archive(Guid projectId)
    {
        try
        {
            await _service.ArchiveAsync(projectId).ConfigureAwait(false);
            return NoContent();
        }
        catch (ProjectAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (ProjectNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
    }

    /// <summary>
    /// Added 2026-10-30 (flat project scoping), per the user's own request: all-time metric
    /// rollups for this project - workflow count, run-status breakdown, asset count, queue-item
    /// counts - for the Projects page's metrics panel. Read-only; requires <c>runs.view</c>
    /// (CanReadRun) since build-permission-enforcement, because the rollups include run counts.
    /// Returns 404 for an unknown or other-tenant project (build-tenant-guards).
    /// </summary>
    /// <summary>Restores an archived project (spec section 15 amendment): projects.manage plus Admin or owner of the project.</summary>
    /// <param name="projectId">The project to restore.</param>
    /// <returns>204, 403 (member but not owner/Admin, or no projects.manage), or 404 (missing, foreign tenant and not-a-member alike).</returns>
    [Audited(GatewayAuditEventTypes.ProjectRestored)]
    [HttpPost("{projectId:guid}/restore")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageProjects)]
    public async Task<IActionResult> Restore(Guid projectId)
    {
        try
        {
            await _service.RestoreAsync(projectId).ConfigureAwait(false);
            return NoContent();
        }
        catch (ProjectAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (ProjectNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
    }

    /// <summary>Returns one project's run metrics, for a caller who can reach the project.</summary>
    /// <param name="projectId">The project.</param>
    /// <returns>200 with the metrics; 404 for a project that is missing, in another tenant, or not reachable by the caller (the same answer).</returns>
    /// <remarks>Steps: resolve the project in the caller's tenant (null when missing or foreign); check project access through the shared policy;
    /// compute the metrics for that project only.</remarks>
    [HttpGet("{projectId:guid}/metrics")]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadRun)]
    public async Task<IActionResult> GetMetrics(Guid projectId)
    {
        // A project id that is missing OR belongs to another tenant resolves to null here, and both
        // get the identical 404 - never a 200 with zeros (build-tenant-guards, Cable G7).
        // Project membership: a project the caller cannot reach is the same 404 as an unknown project.
        if (await _reader.FindAsync(projectId).ConfigureAwait(false) is null
            || !await _projectAccess.CanAccessAsync(projectId, HttpContext.RequestAborted).ConfigureAwait(false))
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "The specified project was not found.");
        }

        var summary = await _metrics.GetProjectMetricsAsync(_tenantContext.Current.Value, projectId).ConfigureAwait(false);
        return Ok(summary);
    }

    /// <summary>Lists a project's members as <c>{ items, totalCount, page, pageSize }</c> (<c>pageSize</c> 1 to 100, default 25), oldest member first.
    /// Read-only, not gated behind <c>projects.manage</c>; the service's project-access check runs before anything is counted.</summary>
    [HttpGet("{projectId:guid}/members")]
    public async Task<IActionResult> ListMembers(Guid projectId, [FromQuery] int? page = null, [FromQuery] int? pageSize = null)
    {
        try
        {
            var (number, size) = AgentPlatform.WebApiGateway.Api.Contracts.PagedResponse.Normalize(page, pageSize);
            var result = await _membership.ListMembersPageAsync(projectId, number, size).ConfigureAwait(false);
            return Ok(AgentPlatform.WebApiGateway.Api.Contracts.PagedResponse.From(result.Items, result.TotalCount, number, size));
        }
        catch (ProjectNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
    }

    /// <summary>Grants a persona to a user on a project. Requires <c>projects.manage</c>.</summary>
    [Audited(GatewayAuditEventTypes.MemberAdded, Required = true)]
    [HttpPost("{projectId:guid}/members")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageProjects)]
    public async Task<IActionResult> AddMember(Guid projectId, [FromBody] AddProjectMemberRequest request)
    {
        try
        {
            // build-platform-audit (T5): a membership grant is REQUIRED - recorded before it is applied; no record, no change (503).
            await HttpContext.RequireAuditAsync(HttpContext.RequestAborted).ConfigureAwait(false);
            await _membership.AddMemberAsync(projectId, request.UserId, request.PersonaRoleId).ConfigureAwait(false);
            return NoContent();
        }
        catch (ProjectAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (ProjectNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (ProjectMemberNotInTenantException ex)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: ex.Message);
        }
        catch (ProjectMemberPersonaNotAllowedException ex)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: ex.Message);
        }
        catch (LastProjectOwnerException ex)
        {
            return LastProjectOwnerConflict(ex);
        }
    }

    /// <summary>Builds the generic 409 returned for a project name collision: it never says which project holds the name, its id, or that it exists elsewhere.</summary>
    /// <returns>A 409 problem with the fixed "not available" message and the code <c>name_not_available</c>.</returns>
    private static ObjectResult NameNotAvailable()
    {
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status409Conflict,
            Title = ProjectNameAlreadyExistsException.PublicMessage,
        };
        problem.Extensions["code"] = ProjectNameAlreadyExistsException.ErrorCode;
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status409Conflict };
    }

    /// <summary>Builds the 409 problem returned when a membership change would leave a project with no Project Owner.</summary>
    /// <param name="ex">The refused change.</param>
    /// <returns>A 409 problem carrying the machine-readable code <c>last_project_owner</c>.</returns>
    private static ObjectResult LastProjectOwnerConflict(LastProjectOwnerException ex)
    {
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status409Conflict,
            Title = "A project must keep at least one Project Owner.",
            Detail = ex.Message,
        };
        problem.Extensions["code"] = LastProjectOwnerException.ErrorCode;
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status409Conflict };
    }

    /// <summary>Revokes a user's membership on a project. Requires <c>projects.manage</c>.</summary>
    [Audited(GatewayAuditEventTypes.MemberRemoved)]
    [HttpDelete("{projectId:guid}/members/{userId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageProjects)]
    public async Task<IActionResult> RemoveMember(Guid projectId, Guid userId)
    {
        try
        {
            await _membership.RemoveMemberAsync(projectId, userId).ConfigureAwait(false);
            return NoContent();
        }
        catch (ProjectAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (ProjectNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (LastProjectOwnerException ex)
        {
            return LastProjectOwnerConflict(ex);
        }
    }
}

/// <summary>Wire request for <see cref="ProjectsController.Create"/>.</summary>
public sealed record CreateProjectRequest(string Name, string? Description);

/// <summary>Wire request for <see cref="ProjectsController.Update"/>.</summary>
public sealed record UpdateProjectRequest(string Name, string? Description);

/// <summary>Wire request for <see cref="ProjectsController.AddMember"/>.</summary>
public sealed record AddProjectMemberRequest(Guid UserId, Guid PersonaRoleId);
