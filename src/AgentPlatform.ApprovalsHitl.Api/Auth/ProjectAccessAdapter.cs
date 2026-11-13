// File: ProjectAccessAdapter.cs
// Wires the Approvals API to the platform's single project-access policy. ApprovalsProjectAccess delegates
// to IProjectAccessPolicy (no second copy of the membership SQL); ProjectsPermissionCheckerAdapter gives
// that policy the canonical database-persona permission checker, as the Registry and Gateway do.

namespace AgentPlatform.ApprovalsHitl.Api.Auth;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ProjectsService.Application.Interfaces;

/// <summary>Approvals' <see cref="IApprovalProjectAccess"/> over the shared <see cref="IProjectAccessPolicy"/>.</summary>
public sealed class ApprovalsProjectAccess : IApprovalProjectAccess
{
    private readonly IProjectAccessPolicy _policy;

    /// <summary>Creates the adapter.</summary>
    /// <param name="policy">The single project-access policy.</param>
    public ApprovalsProjectAccess(IProjectAccessPolicy policy) => _policy = policy;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Ask the shared policy for the caller's scope (Admin: all; otherwise the member projects).
    /// 2. Translate it into the Approvals scope model.
    /// </remarks>
    public async Task<ApprovalProjectScope> GetScopeAsync(Guid tenantId, Guid userId, CancellationToken ct)
    {
        var scope = await _policy.GetAccessScopeAsync(tenantId, userId, ct).ConfigureAwait(false);
        return scope.Unrestricted ? ApprovalProjectScope.All() : ApprovalProjectScope.Only(scope.ProjectIds);
    }
}

/// <summary>Adapter giving the Projects access policy the canonical database permission checker.</summary>
public sealed class ProjectsPermissionCheckerAdapter : AgentPlatform.ProjectsService.Application.Interfaces.IPermissionChecker
{
    private readonly AgentPlatform.IdentityAccess.Application.Interfaces.IPermissionChecker _real;

    /// <summary>Creates the adapter.</summary>
    /// <param name="real">The IdentityAccess permission checker (database personas).</param>
    public ProjectsPermissionCheckerAdapter(AgentPlatform.IdentityAccess.Application.Interfaces.IPermissionChecker real) => _real = real;

    /// <inheritdoc />
    public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) =>
        _real.HasPermissionAsync(tenantId, userId, permissionCode);
}
