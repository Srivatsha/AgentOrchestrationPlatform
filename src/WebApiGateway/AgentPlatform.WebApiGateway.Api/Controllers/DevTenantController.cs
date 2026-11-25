// File: DevTenantController.cs
// Dev-only helpers for the tenant switcher, beside DevAuthController under the same route prefix:
// a listing of users and their tenants for the by-name dev sign-in page, and a tenant switch that
// re-issues a dev token only when the caller is a member of the requested tenant. Both answer 404
// (as if the route did not exist) unless DevEndpointGate says dev endpoints are on, and like the dev
// issuer they must be deleted when a real IdP's acting-tenant mechanism replaces them. The route
// prefix is excluded from tenant resolution in Program.cs, so neither action reads an ambient tenant.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using System.Security.Claims;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Dev-only user listing and tenant switch; see this file's header.</summary>
[ApiController]
[Route("api/v1/dev-auth")]
[AllowAnonymous]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class DevTenantController : ControllerBase
{
    private readonly ITenantMembershipReader _memberships;
    private readonly DevTokenIssuer _issuer;
    private readonly IWebHostEnvironment _environment;
    private readonly IConfiguration _configuration;
    private readonly ILogger<DevTenantController> _logger;

    /// <summary>Creates the controller.</summary>
    /// <param name="memberships">Membership reads.</param>
    /// <param name="issuer">Signs the new token.</param>
    /// <param name="environment">For the dev gate.</param>
    /// <param name="configuration">For the dev gate opt-in.</param>
    /// <param name="logger">Security-relevant events (refused switches).</param>
    public DevTenantController(
        ITenantMembershipReader memberships,
        DevTokenIssuer issuer,
        IWebHostEnvironment environment,
        IConfiguration configuration,
        ILogger<DevTenantController> logger)
    {
        _memberships = memberships;
        _issuer = issuer;
        _environment = environment;
        _configuration = configuration;
        _logger = logger;
    }

    /// <summary>Lists users (name, email) and each user's tenants for the dev sign-in page.</summary>
    /// <param name="search">Optional name or email prefix (at most 64 characters used); adds up to 50 matching users to the dev seed tenants' members.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>200 with the users, or 404 when dev endpoints are off.</returns>
    /// <remarks>
    /// Steps:
    /// 1. 404 unless dev endpoints are enabled here.
    /// 2. Read the dev seed tenants' members plus the search matches (never the whole user table), and map to the wire shape.
    /// </remarks>
    [HttpGet("users")]
    public async Task<IActionResult> ListUsers([FromQuery] string? search, CancellationToken ct)
    {
        if (!DevEndpointGate.IsEnabled(_environment, _configuration))
        {
            return NotFound();
        }

        var users = await _memberships.ListDevSignInUsersAsync(search, ct).ConfigureAwait(false);
        return Ok(new DevUsersHttpResponse(users
            .Select(u => new DevUserHttpItem(u.UserId, u.DisplayName, u.Email,
                u.Tenants.Select(t => new DevUserTenantHttpItem(t.TenantId, t.TenantName)).ToList()))
            .ToList()));
    }

    /// <summary>Issues a fresh dev token for the chosen tenant when the caller is a member of it.</summary>
    /// <param name="request">The tenant to switch to.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>200 with the token; 401 with no valid bearer token; 404 when dev endpoints are off, the tenant is unknown, or the caller is not a member (all identical).</returns>
    /// <remarks>
    /// Steps:
    /// 1. 404 unless dev endpoints are enabled here.
    /// 2. Take the user from the validated "sub" claim only (401 when absent).
    /// 3. Check tenancy.TenantUsers for (tenant, user); an unknown tenant and a non-member both
    ///    fail this check and get the same bare 404. No membership is ever created.
    /// 4. Issue an identity-only token for the user and the new tenant; authority is read from the
    ///    new tenant's database personas on every request.
    /// </remarks>
    [Audited(GatewayAuditEventTypes.TenantSwitched)]
    [HttpPost("switch-tenant")]
    public async Task<IActionResult> SwitchTenant([FromBody] DevSwitchTenantHttpRequest request, CancellationToken ct)
    {
        if (!DevEndpointGate.IsEnabled(_environment, _configuration))
        {
            // build-platform-audit PA-F01: a disabled dev route writes nothing (as if it were not mapped).
            HttpContext.AuditFacts().Handled = true;
            return NotFound();
        }

        var subClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        if (User.Identity?.IsAuthenticated != true || !Guid.TryParse(subClaim, out var userId) || userId == Guid.Empty)
        {
            return Unauthorized();
        }

        if (request.TenantId == Guid.Empty || !await _memberships.IsMemberAsync(userId, request.TenantId, ct).ConfigureAwait(false))
        {
            _logger.LogWarning("Dev tenant switch refused: user {UserId} is not a member of requested tenant {TenantId}.", userId, request.TenantId);
            return NotFound();
        }

        var (token, expiresAtUtc) = _issuer.IssueToken(userId, request.TenantId);
        return Ok(new DevTokenHttpResponse(token, expiresAtUtc));
    }
}
