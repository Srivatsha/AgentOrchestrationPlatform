// File: PermissionAuthorizationHandler.cs
// The one policy handler behind CanStartRun, CanReadRun, CanCancelRun, CanResolveApproval and
// CanReadConnectorCatalog. It never reads a role claim: the user comes from the validated "sub"
// claim, the tenant from the ambient Multi-Tenancy accessor, and the answer from IPermissionChecker
// (request-scoped cache only, so a persona change applies on the next request).
//
// One narrow, documented exception for run start only (the CanStartRun policy, whose requirement sets
// AllowTriggerCaller; rerun and every other policy do not): a trigger-fired run presents the trigger id
// as its subject (the Registry Worker has no persona). At policy level that caller is admitted when the
// database confirms the subject is an enabled trigger of the token's tenant (ITriggerCallerVerifier).
// The policy cannot see the body, so RunsController.StartRun then runs StartWorkflowRequirement, which
// confines the trigger caller to its own trigger's workflow. Interim until build-identity-provider
// introduces allow-listed service clients (spec section 20).

using System.Security.Claims;
using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;

namespace AgentPlatform.WebApiGateway.Api.Auth;

/// <summary>Satisfies a <see cref="PermissionRequirement"/> from the caller's database personas.</summary>
public sealed class PermissionAuthorizationHandler : AuthorizationHandler<PermissionRequirement>
{
    private readonly IPermissionChecker _checker;
    private readonly ITenantContextAccessor _tenant;
    private readonly ITriggerCallerVerifier _triggers;
    private readonly ILogger<PermissionAuthorizationHandler> _logger;

    /// <summary>Creates the handler.</summary>
    /// <param name="checker">The platform's single permission seam.</param>
    /// <param name="tenant">The ambient, claims-populated tenant accessor.</param>
    /// <param name="triggers">Confirms a trigger-fired run's subject (run start only).</param>
    /// <param name="logger">Records every denial (OWASP A09).</param>
    public PermissionAuthorizationHandler(
        IPermissionChecker checker,
        ITenantContextAccessor tenant,
        ITriggerCallerVerifier triggers,
        ILogger<PermissionAuthorizationHandler> logger)
    {
        _checker = checker;
        _tenant = tenant;
        _triggers = triggers;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the caller's user id from the validated sub claim; no valid id means no success.
    /// 2. Read the ambient tenant; none means no success.
    /// 3. Ask IPermissionChecker for the required code; succeed when granted.
    /// 4. Only when the requirement allows a trigger caller (CanStartRun), fall back to the
    ///    enabled-trigger check for the same tenant (any workflow; the workflow is confirmed later).
    /// 5. Otherwise log the denial (code, user, tenant, never token contents) and leave the
    ///    requirement unmet, so the framework answers 403 (or 401 when unauthenticated).
    /// </remarks>
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        var sub = context.User.FindFirst("sub")?.Value ?? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(sub, out var userId) || userId == Guid.Empty)
        {
            return;
        }

        Guid tenantId;
        try
        {
            tenantId = _tenant.Current.Value;
        }
        catch (TenantContextNotSetException)
        {
            return;
        }

        if (await _checker.HasPermissionAsync(tenantId, userId, requirement.PermissionCode).ConfigureAwait(false))
        {
            context.Succeed(requirement);
            return;
        }

        if (requirement.AllowTriggerCaller
            && await _triggers.IsEnabledTriggerAsync(tenantId, userId, null, CancellationToken.None).ConfigureAwait(false))
        {
            context.Succeed(requirement);
            return;
        }

        _logger.LogWarning(
            "Permission {PermissionCode} denied for user {UserId} in tenant {TenantId}.",
            requirement.PermissionCode, userId, tenantId);
    }
}
