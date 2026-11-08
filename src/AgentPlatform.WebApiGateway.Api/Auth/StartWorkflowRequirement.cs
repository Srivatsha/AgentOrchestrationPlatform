// File: StartWorkflowRequirement.cs
// The resource-based half of run start. The CanStartRun policy handler cannot see the request body, so
// it only decides "persona with runs.start, or any enabled trigger of this tenant". This requirement is
// evaluated by the controller with the requested workflow id as the resource: a persona holding
// runs.start may start any workflow; a trigger caller may start ONLY the workflow its own trigger
// belongs to (interim until build-identity-provider introduces allow-listed service clients, spec section 20).

using System.Security.Claims;
using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;

namespace AgentPlatform.WebApiGateway.Api.Auth;

/// <summary>Requires the caller to be allowed to start a specific workflow (the resource is its <see cref="Guid"/> id).</summary>
public sealed class StartWorkflowRequirement : IAuthorizationRequirement
{
}

/// <summary>Satisfies a <see cref="StartWorkflowRequirement"/> for a persona with runs.start or for that workflow's own trigger.</summary>
public sealed class StartWorkflowAuthorizationHandler : AuthorizationHandler<StartWorkflowRequirement, Guid>
{
    private readonly IPermissionChecker _checker;
    private readonly ITenantContextAccessor _tenant;
    private readonly ITriggerCallerVerifier _triggers;
    private readonly ILogger<StartWorkflowAuthorizationHandler> _logger;

    /// <summary>Creates the handler.</summary>
    /// <param name="checker">The platform's single permission seam.</param>
    /// <param name="tenant">The ambient, claims-populated tenant accessor.</param>
    /// <param name="triggers">Confirms a trigger-fired run's subject belongs to the requested workflow.</param>
    /// <param name="logger">Records every denial (OWASP A09).</param>
    public StartWorkflowAuthorizationHandler(
        IPermissionChecker checker,
        ITenantContextAccessor tenant,
        ITriggerCallerVerifier triggers,
        ILogger<StartWorkflowAuthorizationHandler> logger)
    {
        _checker = checker;
        _tenant = tenant;
        _triggers = triggers;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the user id from the validated sub claim and the ambient tenant; either missing means no success.
    /// 2. Succeed when the persona grants runs.start (any workflow).
    /// 3. Otherwise succeed only when the subject is an enabled trigger of THIS workflow in this tenant
    ///    (the workflow not soft-deleted).
    /// 4. Otherwise log the denial and leave the requirement unmet.
    /// </remarks>
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, StartWorkflowRequirement requirement, Guid workflowId)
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

        if (await _checker.HasPermissionAsync(tenantId, userId, PermissionCodes.RunsStart).ConfigureAwait(false)
            || await _triggers.IsEnabledTriggerAsync(tenantId, userId, workflowId, CancellationToken.None).ConfigureAwait(false))
        {
            context.Succeed(requirement);
            return;
        }

        _logger.LogWarning(
            "Run start of workflow {WorkflowId} denied for user {UserId} in tenant {TenantId}: no runs.start and not that workflow's trigger.",
            workflowId, userId, tenantId);
    }
}
