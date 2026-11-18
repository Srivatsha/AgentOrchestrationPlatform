// File: AdminUsersController.cs
// The Admin-only user administration reads for the Console's Users and Personas pages (build-admin-users):
// the tenant's user list (with email and the personas each user holds) and the holders of each persona.
// Both routes need personas.manage - checked by the CanManagePersonas policy here and again inside
// ITenantUserAdminService (defense in depth). The tenant is always the validated token's; a client can never name
// one. Email is returned ONLY from these routes; the name-only Studio directory (directory/members) is unchanged.
//
// Assigning and revoking personas stays on PersonasController (by user id); the last-Admin guard there answers a
// distinct 409 with code LastAdmin.

namespace AgentPlatform.WebApiGateway.Api.Controllers;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Domain.Exceptions;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

/// <summary>Admin-only listing of tenant users and persona holders.</summary>
[ApiController]
[Route("api/v1/admin")]
[Authorize(Policy = AuthorizationPolicyNames.CanManagePersonas)]
public sealed class AdminUsersController : ControllerBase
{
    private readonly ITenantUserAdminService _service;
    private readonly ITenantContextAccessor _tenantContext;

    /// <summary>Creates the controller.</summary>
    /// <param name="service">The Admin-only user directory service.</param>
    /// <param name="tenantContext">The validated tenant context.</param>
    public AdminUsersController(ITenantUserAdminService service, ITenantContextAccessor tenantContext)
    {
        _service = service;
        _tenantContext = tenantContext;
    }

    /// <summary>Lists the tenant's users with email, personas and status.</summary>
    /// <param name="search">Optional text matched against display name and email.</param>
    /// <param name="page">1-based page (default 1).</param>
    /// <param name="pageSize">Rows per page, 1 to 100 (default 25).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>200 with <c>{ items, totalCount, page, pageSize }</c>; 403 for a caller without personas.manage.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The policy has already required personas.manage.
    /// 2. Call the service with the token's tenant only (never a request parameter); the search filter applies before the count.
    /// 3. The page (ordered by name then id) is cut in the database query; the controller only wraps it in the envelope.
    /// 4. Map a defense-in-depth denial from the service to the same 403.
    /// </remarks>
    [HttpGet("users")]
    public async Task<IActionResult> ListUsers([FromQuery] string? search = null, [FromQuery] int? page = null, [FromQuery] int? pageSize = null, CancellationToken cancellationToken = default)
    {
        try
        {
            var (number, size) = PagedResponse.Normalize(page, pageSize);
            var result = await _service.ListUsersAsync(_tenantContext.Current.Value, search, number, size, cancellationToken).ConfigureAwait(false);
            return Ok(PagedResponse.From(result.Items, result.TotalCount, number, size));
        }
        catch (PersonaAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
    }

    /// <summary>Lists every persona with the people who hold it.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>200 with the personas and their holders; 403 for a caller without personas.manage.</returns>
    [HttpGet("personas/holders")]
    public async Task<IActionResult> ListPersonaHolders(CancellationToken cancellationToken = default)
    {
        try
        {
            return Ok(await _service.ListPersonaHoldersAsync(_tenantContext.Current.Value, cancellationToken).ConfigureAwait(false));
        }
        catch (PersonaAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
    }
}
