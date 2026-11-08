// File: ProjectsController.cs
// Added 2026-10-29 (Tier 5, build-console-orchestrator-modules). Translates HTTP <-> the real
// Projects Service (Tier 4) calls only - every actual authorization check (projects.manage) is
// enforced inside IProjectService/IProjectMembershipService themselves, not here; this controller
// just resolves the tenant and maps domain exceptions to HTTP status codes, mirroring
// RunsController.cs's own established shape. Returns the Application-layer DTOs directly as JSON
// (no separate wire-Contracts layer) - a deliberate simplification over RunsController's own
// Contracts/ split, reasonable for a first pass over five new, not-yet-externally-published routes.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.ProjectsService.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for the Projects module: list/create/archive projects and manage membership.</summary>
[ApiController]
[Route("api/v1/projects")]
[Authorize]
public sealed class ProjectsController : ControllerBase
{
    private readonly IProjectReader _reader;
    private readonly IProjectService _service;
    private readonly IProjectMembershipService _membership;
    /// <summary>Added 2026-10-30 (flat project scoping), for <see cref="GetMetrics"/> only.</summary>
    private readonly IPlatformMetricsService _metrics;
    /// <summary>Added 2026-10-30 (flat project scoping), for <see cref="GetMetrics"/> only.</summary>
    private readonly ITenantContextAccessor _tenantContext;

    /// <summary>Creates the controller.</summary>
    public ProjectsController(
        IProjectReader reader,
        IProjectService service,
        IProjectMembershipService membership,
        IPlatformMetricsService metrics,
        ITenantContextAccessor tenantContext)
    {
        _reader = reader;
        _service = service;
        _membership = membership;
        _metrics = metrics;
        _tenantContext = tenantContext;
    }

    /// <summary>Lists every active project visible to the ambient tenant.</summary>
    [HttpGet]
    public async Task<IActionResult> List() => Ok(await _reader.ListForTenantAsync().ConfigureAwait(false));

    /// <summary>Creates a project. Requires <c>projects.manage</c>, enforced by IProjectService itself.</summary>
    [HttpPost]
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
        catch (ProjectNameAlreadyExistsException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message);
        }
    }

    /// <summary>
    /// Added 2026-11-01 (Edit Project UX gap): renames a project and/or replaces its description.
    /// Requires <c>projects.manage</c>, enforced by IProjectService itself.
    /// </summary>
    [HttpPut("{projectId:guid}")]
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
        catch (ProjectNameAlreadyExistsException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message);
        }
    }

    /// <summary>Archives a project (soft, idempotent). Requires <c>projects.manage</c>.</summary>
    [HttpPost("{projectId:guid}/archive")]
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
    [HttpGet("{projectId:guid}/metrics")]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadRun)]
    public async Task<IActionResult> GetMetrics(Guid projectId)
    {
        // A project id that is missing OR belongs to another tenant resolves to null here, and both
        // get the identical 404 - never a 200 with zeros (build-tenant-guards, Cable G7).
        if (await _reader.FindAsync(projectId).ConfigureAwait(false) is null)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "The specified project was not found.");
        }

        var summary = await _metrics.GetProjectMetricsAsync(_tenantContext.Current.Value, projectId).ConfigureAwait(false);
        return Ok(summary);
    }

    /// <summary>Lists a project's members. Read-only, not gated behind <c>projects.manage</c>.</summary>
    [HttpGet("{projectId:guid}/members")]
    public async Task<IActionResult> ListMembers(Guid projectId)
    {
        try
        {
            return Ok(await _membership.ListMembersAsync(projectId).ConfigureAwait(false));
        }
        catch (ProjectNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
    }

    /// <summary>Grants a persona to a user on a project. Requires <c>projects.manage</c>.</summary>
    [HttpPost("{projectId:guid}/members")]
    public async Task<IActionResult> AddMember(Guid projectId, [FromBody] AddProjectMemberRequest request)
    {
        try
        {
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
    }

    /// <summary>Revokes a user's membership on a project. Requires <c>projects.manage</c>.</summary>
    [HttpDelete("{projectId:guid}/members/{userId:guid}")]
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
    }
}

/// <summary>Wire request for <see cref="ProjectsController.Create"/>.</summary>
public sealed record CreateProjectRequest(string Name, string? Description);

/// <summary>Wire request for <see cref="ProjectsController.Update"/>.</summary>
public sealed record UpdateProjectRequest(string Name, string? Description);

/// <summary>Wire request for <see cref="ProjectsController.AddMember"/>.</summary>
public sealed record AddProjectMemberRequest(Guid UserId, Guid PersonaRoleId);
