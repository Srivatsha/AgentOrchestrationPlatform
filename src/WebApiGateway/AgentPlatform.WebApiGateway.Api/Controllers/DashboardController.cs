// File: DashboardController.cs
// HTTP entry point for the Console's Dashboard landing page (component-technical-specification.md
// section 19, Tier 4.5, build-platform-dashboard, revised 2026-11-07). Read-only; it holds no business
// logic and calls IPlatformMetricsService. It requires runs.view (CanReadRun) because the cards are run
// and queue rollups. An optional projectId scopes the run family only; it is validated through
// IProjectReader for the caller's tenant first, and a missing or foreign project gets the same 404
// ProjectsController.GetMetrics returns.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for the Console's Dashboard landing page.</summary>
[ApiController]
[Route("api/v1/dashboard")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class DashboardController : ControllerBase
{
    private readonly IPlatformMetricsService _metrics;
    private readonly ITenantContextAccessor _tenantContext;
    private readonly IProjectReader _projects;
    private readonly CallerProjectAccess _projectAccess;

    /// <summary>Creates the controller.</summary>
    /// <param name="metrics">The metrics rollup service.</param>
    /// <param name="tenantContext">The ambient, claim-derived tenant.</param>
    /// <param name="projects">Validates a supplied project id for the caller's tenant.</param>
    public DashboardController(IPlatformMetricsService metrics, ITenantContextAccessor tenantContext, IProjectReader projects, CallerProjectAccess projectAccess)
    {
        _metrics = metrics;
        _tenantContext = tenantContext;
        _projects = projects;
        _projectAccess = projectAccess;
    }

    /// <summary>Returns every Dashboard card's data for the ambient tenant in one call; requires runs.view.</summary>
    /// <remarks>
    /// Steps:
    /// 1. When projectId is supplied, resolve it through IProjectReader (tenant-filtered); a missing or
    ///    foreign project returns the identical 404 problem response as the project metrics route.
    /// 2. Clamp windowDays to 1..90 and compute windowStart as that many days before now (UTC).
    /// 3. Call the metrics service with the tenant from validated claims, never from the request.
    /// </remarks>
    /// <param name="windowDays">How many days back the window covers, clamped to 1..90. Default 7.</param>
    /// <param name="projectId">Optional project to scope the run family to.</param>
    [HttpGet("summary")]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadRun)]
    public async Task<IActionResult> GetSummary([FromQuery] int windowDays = 7, [FromQuery] Guid? projectId = null)
    {
        // Project membership: a project the caller cannot reach is the same 404 as an unknown project.
        if (projectId is not null
            && (await _projects.FindAsync(projectId.Value).ConfigureAwait(false) is null
                || !await _projectAccess.CanAccessAsync(projectId, HttpContext.RequestAborted).ConfigureAwait(false)))
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "The specified project was not found.");
        }

        var windowStart = DateTimeOffset.UtcNow.AddDays(-Math.Clamp(windowDays, 1, 90));
        var summary = await _metrics.GetDashboardSummaryAsync(
            _tenantContext.Current.Value, projectId, windowStart, await _projectAccess.GetListFilterAsync(HttpContext.RequestAborted).ConfigureAwait(false)).ConfigureAwait(false);
        return Ok(summary);
    }

    /// <summary>Returns daily run-outcome and LLM-cost buckets for the Dashboard charts; requires runs.view. Read-only, not audited (as the summary).</summary>
    /// <remarks>
    /// Steps:
    /// 1. days must be 7 or 30, otherwise 400.
    /// 2. When projectId is supplied, resolve it through IProjectReader and IProjectAccessPolicy (via CallerProjectAccess);
    ///    an unknown or unreachable project returns the same 404 as the summary.
    /// 3. Call the metrics service with the tenant from claims and the caller's reachable-project filter.
    /// </remarks>
    /// <param name="days">7 or 30. Default 7.</param>
    /// <param name="projectId">Optional project to limit to.</param>
    [HttpGet("daily")]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadRun)]
    public async Task<IActionResult> GetDaily([FromQuery] int days = 7, [FromQuery] Guid? projectId = null)
    {
        if (days is not (7 or 30))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "days must be 7 or 30.");
        }

        if (projectId is not null
            && (await _projects.FindAsync(projectId.Value).ConfigureAwait(false) is null
                || !await _projectAccess.CanAccessAsync(projectId, HttpContext.RequestAborted).ConfigureAwait(false)))
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "The specified project was not found.");
        }

        var daily = await _metrics.GetDailyBucketsAsync(
            _tenantContext.Current.Value, days, projectId, await _projectAccess.GetListFilterAsync(HttpContext.RequestAborted).ConfigureAwait(false)).ConfigureAwait(false);
        return Ok(daily);
    }
}
