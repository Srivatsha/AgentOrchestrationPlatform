// File: IApprovalProjectAccess.cs
// A thin port onto the platform's single project-access policy (IProjectAccessPolicy). The Approvals API
// is reachable directly with the same user bearer tokens as the Gateway, so it enforces project
// membership itself rather than trusting the Gateway. The implementation (in the Api host) delegates to
// the shared policy; the membership SQL lives only there.

namespace AgentPlatform.ApprovalsHitl.Application.Interfaces;

using AgentPlatform.ApprovalsHitl.Application.Models;

/// <summary>Resolves which projects a user may see approval tasks for.</summary>
public interface IApprovalProjectAccess
{
    /// <summary>Gets the caller's project scope.</summary>
    /// <param name="tenantId">The validated tenant.</param>
    /// <param name="userId">The validated caller.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>All projects for a tenant Admin, otherwise the projects the caller is a member of.</returns>
    Task<ApprovalProjectScope> GetScopeAsync(Guid tenantId, Guid userId, CancellationToken ct);

    /// <summary>
    /// Whether the user is a tenant administrator: holds <c>personas.manage</c> per the database personas. This is the
    /// ONE Admin check in Approvals (override resolve, visibility of every task, SLA escalation); no role is matched by name.
    /// </summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The user.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True for a tenant administrator.</returns>
    Task<bool> IsTenantAdministratorAsync(Guid tenantId, Guid userId, CancellationToken ct);
}
