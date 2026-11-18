// File: ProjectAccessAdapter.cs
// Wires the Approvals API to the platform's single project-access policy. ApprovalsProjectAccess delegates
// to IProjectAccessPolicy (no second copy of the membership SQL). The adapter giving that policy the persona
// checker is registered once, by the Gateway Infrastructure (one registration in the merged host).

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

    /// <inheritdoc />
    public Task<bool> IsTenantAdministratorAsync(Guid tenantId, Guid userId, CancellationToken ct) =>
        _policy.IsTenantAdministratorAsync(tenantId, userId, ct);
}

