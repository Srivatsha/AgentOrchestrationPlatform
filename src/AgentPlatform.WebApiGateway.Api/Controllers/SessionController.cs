// File: SessionController.cs
// Fixes a real reported UX bug: Console's top-bar chrome (AppShell.tsx - the sidebar's user label
// and the header's tenant badge) was rendering the signed-in user's raw tenancy.Users.UserId GUID
// and the raw tenancy.Tenants.TenantId GUID verbatim - there was no endpoint anywhere that
// resolved either id to a human-readable name. This is that endpoint: a single, simple,
// read-only "who am I, in human terms" lookup, deliberately not a general-purpose tenant/user
// directory (no route accepts a tenant/user id from the caller - see ResolveTenantId/
// ResolveUserId below, the same ambient-claims-only pattern ApprovalsController.ResolveUserId and
// WorkflowStudioChatSessionsController.ResolveTenantId/ResolveUserId already establish).

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for resolving the current signed-in caller's own display names.</summary>
[ApiController]
[Route("api/v1/session")]
[Authorize]
public sealed class SessionController : ControllerBase
{
    private readonly ISessionProfileReader _profileReader;
    private readonly ITenantContextAccessor _tenantContext;

    /// <summary>Creates the controller.</summary>
    /// <param name="profileReader">Resolves the caller's own tenant/user ids into display names.</param>
    /// <param name="tenantContext">The ambient, claims-populated tenant accessor.</param>
    public SessionController(ISessionProfileReader profileReader, ITenantContextAccessor tenantContext)
    {
        _profileReader = profileReader;
        _tenantContext = tenantContext;
    }

    /// <summary>
    /// Resolves the CALLER'S OWN tenant name and display name - never another tenant's or user's,
    /// since both ids below come only from the ambient tenant accessor and the validated "sub"
    /// claim, never from a route/query parameter.
    /// </summary>
    /// <param name="ct">Propagates cancellation.</param>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the tenant and user from the ambient accessor and the validated sub claim.
    /// 2. Read the display names for exactly those ids.
    /// 3. Read the permission codes the caller's database personas grant (UX only; the server
    ///    re-checks every call).
    /// </remarks>
    /// <returns>200 with either name set to <c>null</c> if that row could not be resolved (an
    /// honest partial result, not a 404/500 - Console's chrome falls back to the raw id in that
    /// case, see AppShell.tsx).</returns>
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();

        var profile = await _profileReader.GetSessionProfileAsync(tenantId, userId, ct).ConfigureAwait(false);

        var permissionCodes = await _profileReader.GetPermissionCodesAsync(tenantId, userId, ct).ConfigureAwait(false);

        return Ok(new SessionProfileHttpResponse(profile?.TenantName, profile?.UserDisplayName, permissionCodes));
    }

    /// <summary>Resolves the calling tenant from the ambient, claims-populated Multi-Tenancy accessor - the same pattern ApprovalsController/WorkflowStudioChatSessionsController already establish.</summary>
    private Guid ResolveTenantId() => _tenantContext.Current.Value;

    /// <summary>Resolves the calling user from the validated "sub" claim - never from the request body or a route parameter, exactly as ApprovalsController.ResolveUserId already establishes.</summary>
    /// <exception cref="InvalidOperationException">Thrown if the "sub" claim is missing or malformed on an otherwise-authenticated request - a configuration/token-issuance defect, not a normal caller error, since [Authorize] already guarantees an authenticated principal reached here.</exception>
    private Guid ResolveUserId()
    {
        var subClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(subClaim, out var userId) && userId != Guid.Empty
            ? userId
            : throw new InvalidOperationException("Authenticated request has no valid 'sub' claim.");
    }
}
