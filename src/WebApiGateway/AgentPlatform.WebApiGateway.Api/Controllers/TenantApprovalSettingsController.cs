// File: TenantApprovalSettingsController.cs
// The tenant setting "Require a second person" (build-simple-approvals, owner decision 2026-12-02). On (the default for every tenant) the person who made an item may not approve or publish it; off,
// they may, and each such approval is audited as self-approved. No business logic here: the controller calls ITenantApprovalSettingsService and applies the tenant-administrator rule.
//   GET  api/v1/tenant/approval-settings   anyone who can view the catalog (agents.view) reads the one flag, so a maker's screen knows whether to offer Approve on their own item;
//                                          the "who and when" of the last change is returned to a tenant Admin only.
//   PUT  api/v1/tenant/approval-settings   tenant Admin only (403 for anyone else, audited Denied); body { requireSecondPerson }; every change writes identity.approval-settings.updated.
// The tenant and the acting user come from the validated token, never from the request. The request body holds only the new value.

using System.Security.Claims;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.WebApiGateway.Api.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Reads and changes the tenant's "Require a second person" setting.</summary>
[ApiController]
[Route("api/v1/tenant/approval-settings")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class TenantApprovalSettingsController : CatalogControllerBase
{
    private readonly ITenantApprovalSettingsService _settings;
    private readonly IProjectAccessPolicy _access;
    private readonly ITenantContextAccessor _tenant;

    /// <summary>Creates the controller.</summary>
    /// <param name="settings">Reads and writes the setting.</param>
    /// <param name="access">Answers whether the caller is a tenant administrator.</param>
    /// <param name="tenant">The ambient tenant, populated from validated claims.</param>
    public TenantApprovalSettingsController(ITenantApprovalSettingsService settings, IProjectAccessPolicy access, ITenantContextAccessor tenant)
    {
        _settings = settings;
        _access = access;
        _tenant = tenant;
    }

    /// <summary>Reads the setting.</summary>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 <see cref="ApprovalSettingsResponse"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Policy agents.view; the tenant comes from the validated claims.
    /// 2. Read the tenant's setting (no row is reported as "required").
    /// 3. Say whether the caller may change it (a tenant Admin); only an Admin also gets who changed it and when.
    /// </remarks>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> Get(CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var current = await _settings.GetAsync(_tenant.Current.Value, cancellationToken).ConfigureAwait(false);
        var isAdmin = await _access.IsTenantAdministratorAsync(_tenant.Current.Value, CallerUserId(), cancellationToken).ConfigureAwait(false);
        return Ok(new ApprovalSettingsResponse(current.RequireSecondPerson, isAdmin, isAdmin ? current.UpdatedAt : null, isAdmin ? current.UpdatedByUserId : null));
    });

    /// <summary>Changes the setting.</summary>
    /// <param name="request">The new value.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 with the stored setting; 403 for anyone who is not a tenant Admin.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Policy agents.manage, then the tenant-administrator rule (the extra rule: a Project Owner also holds agents.manage). A non-administrator is a 403 the audited pipeline records as Denied.
    /// 2. Put the new value on the audit facts, write the REQUIRED audit record (RequireAuditAsync, 503 and no change if it fails), then save it with the acting user (tenant and user from the token).
    /// 3. The record identity.approval-settings.updated is written before the change (Granted); a refusal is recorded Denied by the pipeline.
    /// </remarks>
    [Audited(GatewayAuditEventTypes.ApprovalSettingsUpdated, Required = true)]
    [HttpPut]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAgent)]
    public Task<IActionResult> Put([FromBody] ApprovalSettingsRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var userId = CallerUserId();
        if (!await _access.IsTenantAdministratorAsync(_tenant.Current.Value, userId, cancellationToken).ConfigureAwait(false))
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "'Require a second person' is a tenant-wide setting and needs a tenant administrator.");
        }

        HttpContext.AuditFacts().Set("requireSecondPerson", request.RequireSecondPerson);
        // REQUIRED audit (owner rule): recorded before the change; a failed audit write is a 503 and the row stays as it was.
        await HttpContext.RequireAuditAsync(cancellationToken).ConfigureAwait(false);
        var stored = await _settings.SetAsync(_tenant.Current.Value, request.RequireSecondPerson, userId, cancellationToken).ConfigureAwait(false);
        return Ok(new ApprovalSettingsResponse(stored.RequireSecondPerson, true, stored.UpdatedAt, stored.UpdatedByUserId));
    });

    /// <summary>The caller from the validated "sub" claim, never from the request body.</summary>
    /// <returns>The caller's user id.</returns>
    /// <exception cref="InvalidOperationException">The authenticated request has no valid sub claim.</exception>
    private Guid CallerUserId()
    {
        var sub = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(sub, out var userId) && userId != Guid.Empty
            ? userId
            : throw new InvalidOperationException("Authenticated request has no valid 'sub' claim.");
    }
}

/// <summary>Wire body of PUT api/v1/tenant/approval-settings.</summary>
/// <param name="RequireSecondPerson">True when the maker may not approve their own item; false to allow audited self-approval.</param>
public sealed record ApprovalSettingsRequest(bool RequireSecondPerson);

/// <summary>Wire answer of GET and PUT api/v1/tenant/approval-settings.</summary>
/// <param name="RequireSecondPerson">True when a second person is required (the default).</param>
/// <param name="CanChange">True when the caller is a tenant Admin and may change it.</param>
/// <param name="UpdatedAt">When it was last changed (tenant Admin only; null for others and for a never-changed setting).</param>
/// <param name="UpdatedByUserId">Who last changed it (tenant Admin only).</param>
public sealed record ApprovalSettingsResponse(bool RequireSecondPerson, bool CanChange, DateTime? UpdatedAt, Guid? UpdatedByUserId);
