// File: IApprovalAuthorizationService.cs
// Enforces component-technical-specification.md §5's Security checklist: "Only a task's resolved
// assignee (or a role with override permission) can call ResolveAsync - enforced server-side
// against the assignee record, not the caller's claimed identity alone." Kept as its own
// interface (ISP) so ApprovalTaskService's ResolveAsync depends on an authorization port, not
// directly on IAssigneeResolutionService's broader resolution API.

namespace AgentPlatform.ApprovalsHitl.Application.Interfaces;

using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>Decides whether a given user may resolve a given approval task.</summary>
public interface IApprovalAuthorizationService
{
    /// <summary>
    /// Checks whether <paramref name="resolver"/> may resolve <paramref name="task"/>: either
    /// because they match its stored <see cref="ApprovalTask.AssigneeRule"/>, or because they
    /// hold the configured override role within <paramref name="tenantId"/>.
    /// </summary>
    /// <param name="task">The task being resolved.</param>
    /// <param name="tenantId">The task's owning tenant (already resolved by the caller via the tenant-filtered <c>RunHistory</c> lookup).</param>
    /// <param name="resolver">The caller attempting to resolve it.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> if authorized.</returns>
    Task<bool> CanResolveAsync(ApprovalTask task, Guid tenantId, UserId resolver, CancellationToken cancellationToken);
}
