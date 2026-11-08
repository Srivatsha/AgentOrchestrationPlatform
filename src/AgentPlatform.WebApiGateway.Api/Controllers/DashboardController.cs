// File: DashboardController.cs
// Added 2026-10-29 (Tier 4.5, build-platform-dashboard). Read-only - see IPlatformMetricsService.cs's
// own header for why. Requires runs.view (CanReadRun) since build-permission-enforcement: the cards
// are run and queue rollups, so a caller who cannot read runs cannot read them here either.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for the Console's Dashboard landing page.</summary>
[ApiController]
[Route("api/v1/dashboard")]
[Authorize]
public sealed class DashboardController : ControllerBase
{
    private readonly IPlatformMetricsService _metrics;
    private readonly ITenantContextAccessor _tenantContext;

    /// <summary>Creates the controller.</summary>
    public DashboardController(IPlatformMetricsService metrics, ITenantContextAccessor tenantContext)
    {
        _metrics = metrics;
        _tenantContext = tenantContext;
    }

    /// <summary>Returns every Dashboard card's data for the ambient tenant in one call.</summary>
    /// <param name="windowDays">How many days back the window covers. Default 7.</param>
    [HttpGet("summary")]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadRun)]
    public async Task<IActionResult> GetSummary([FromQuery] int windowDays = 7)
    {
        var windowStart = DateTimeOffset.UtcNow.AddDays(-Math.Clamp(windowDays, 1, 90));
        var summary = await _metrics.GetDashboardSummaryAsync(_tenantContext.Current.Value, windowStart).ConfigureAwait(false);
        return Ok(summary);
    }
}
