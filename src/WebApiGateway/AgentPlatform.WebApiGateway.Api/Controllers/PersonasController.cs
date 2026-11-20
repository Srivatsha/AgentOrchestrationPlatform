// File: PersonasController.cs
// Route authorization (build-platform-api-consolidation): every write declares the SAME permission code the service checks inside (defence in depth; the service check stays). Reads stay authenticated-only because no *.view code exists and the service scopes what each member sees.
// Added 2026-10-29 (Tier 5). Translates HTTP <-> the real Identity & Access Service (Tier 4)
// calls - authorization (personas.manage) is enforced inside IPersonaAssignmentService itself.
// The highest-blast-radius module in this build (component-technical-specification.md §1's
// addendum) - every mutating action here re-validates server-side, never a client-side shortcut.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Domain.Exceptions;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using AgentPlatform.WebApiGateway.Api.Auth;
using Microsoft.AspNetCore.Mvc;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for the Personas module: list personas, assign/revoke persona grants.</summary>
[ApiController]
[Route("api/v1/personas")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class PersonasController : ControllerBase
{
    private readonly IPersonaCatalog _catalog;
    private readonly IPersonaAssignmentService _assignment;
    private readonly ITenantContextAccessor _tenantContext;

    /// <summary>Creates the controller.</summary>
    public PersonasController(IPersonaCatalog catalog, IPersonaAssignmentService assignment, ITenantContextAccessor tenantContext)
    {
        _catalog = catalog;
        _assignment = assignment;
        _tenantContext = tenantContext;
    }

    /// <summary>Lists every persona and the full permission set it grants. Not tenant-varying -
    /// see IPersonaCatalog.cs's own header for why.</summary>
    [HttpGet]
    public async Task<IActionResult> List() =>
        Ok(await _catalog.ListPersonasAsync(_tenantContext.Current.Value).ConfigureAwait(false));

    /// <summary>Lists the personas currently assigned to one user in the ambient tenant.</summary>
    [HttpGet("assigned/{userId:guid}")]
    public async Task<IActionResult> ListAssigned(Guid userId) =>
        Ok(await _assignment.ListAssignedAsync(_tenantContext.Current.Value, userId).ConfigureAwait(false));

    /// <summary>Grants a persona to a user. Requires <c>personas.manage</c>.</summary>
    [Audited(GatewayAuditEventTypes.PersonaAssigned, Required = true)]
    [HttpPost("assign")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManagePersonas)]
    public async Task<IActionResult> Assign([FromBody] PersonaAssignmentRequest request)
    {
        try
        {
            // build-platform-audit (T5): a persona grant is REQUIRED - recorded before it is applied; no record, no change (503).
            await HttpContext.RequireAuditAsync(HttpContext.RequestAborted).ConfigureAwait(false);
            await _assignment.AssignAsync(_tenantContext.Current.Value, request.UserId, request.PersonaRoleId).ConfigureAwait(false);
            return NoContent();
        }
        catch (PersonaAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
    }

    /// <summary>Revokes a user's persona grant. Requires <c>personas.manage</c>; rejected if this
    /// would leave the tenant with zero Admins.</summary>
    [Audited(GatewayAuditEventTypes.PersonaRevoked)]
    [HttpPost("revoke")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManagePersonas)]
    public async Task<IActionResult> Revoke([FromBody] PersonaAssignmentRequest request)
    {
        try
        {
            await _assignment.RevokeAsync(_tenantContext.Current.Value, request.UserId, request.PersonaRoleId).ConfigureAwait(false);
            return NoContent();
        }
        catch (PersonaAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (LastAdminAssignmentException ex)
        {
            // build-admin-users: a distinct, machine-readable error the Console can show instead of a generic failure.
            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "The last Admin cannot be removed.",
                Detail = ex.Message,
            };
            problem.Extensions["code"] = "LastAdmin";
            return new ObjectResult(problem) { StatusCode = StatusCodes.Status409Conflict };
        }
    }
}

/// <summary>Wire request for <see cref="PersonasController.Assign"/>/<see cref="PersonasController.Revoke"/>.</summary>
public sealed record PersonaAssignmentRequest(Guid UserId, Guid PersonaRoleId);
