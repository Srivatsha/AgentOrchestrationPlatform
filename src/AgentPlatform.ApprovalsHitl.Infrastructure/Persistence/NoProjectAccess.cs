// File: NoProjectAccess.cs
// The fail-closed default IApprovalProjectAccess: an empty project scope, so only tasks of workflows with
// no project are visible. Hosts that serve users (the Approvals API) replace it with the adapter over the
// shared IProjectAccessPolicy; hosts that never serve a user request (the SLA worker) never consult it.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;

/// <summary>An <see cref="IApprovalProjectAccess"/> that grants no project.</summary>
public sealed class NoProjectAccess : IApprovalProjectAccess
{
    /// <inheritdoc />
    public Task<ApprovalProjectScope> GetScopeAsync(Guid tenantId, Guid userId, CancellationToken ct) =>
        Task.FromResult(ApprovalProjectScope.Only(Array.Empty<Guid>()));

    /// <inheritdoc />
    /// <remarks>Fail closed: nobody is an administrator until a host registers the real policy adapter.</remarks>
    public Task<bool> IsTenantAdministratorAsync(Guid tenantId, Guid userId, CancellationToken ct) => Task.FromResult(false);
}
