// File: ApprovalAuthorizationService.cs
// The concrete IApprovalAuthorizationService, enforcing component-technical-specification.md §5's
// Security checklist: "Only a task's resolved assignee (or a role with override permission) can
// call ResolveAsync - enforced server-side against the assignee record, not the caller's claimed
// identity alone." Lives in Application (not Infrastructure) because it needs no concrete SDK of
// its own - it composes IAssigneeResolutionService (a port) and configured options, matching the
// Project structure convention's placement of use-case orchestration in Application/Services.

namespace AgentPlatform.ApprovalsHitl.Application.Services;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>The concrete <see cref="IApprovalAuthorizationService"/>.</summary>
public sealed class ApprovalAuthorizationService : IApprovalAuthorizationService
{
    private readonly IAssigneeResolutionService _assigneeResolver;
    private readonly IApprovalProjectAccess _projectAccess;

    /// <summary>Creates the authorization service.</summary>
    /// <param name="assigneeResolver">Used to check the task's own assignee rule.</param>
    /// <param name="projectAccess">The single Admin check (personas.manage via the database personas) used for the override.</param>
    public ApprovalAuthorizationService(IAssigneeResolutionService assigneeResolver, IApprovalProjectAccess projectAccess)
    {
        _assigneeResolver = assigneeResolver;
        _projectAccess = projectAccess;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Check whether the resolver matches the task's own stored AssigneeRule.
    /// 2. If not, check whether the resolver is a tenant administrator (personas.manage held through a
    ///    database persona in the task's owning tenant) - "a role with override permission," per the
    ///    Security checklist. No role is matched by name.
    /// 3. Authorized if either check passes.
    /// </remarks>
    public async Task<bool> CanResolveAsync(ApprovalTask task, Guid tenantId, UserId resolver, CancellationToken cancellationToken)
    {
        if (await _assigneeResolver.IsMemberAsync(task.AssigneeRule, tenantId, resolver, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        return await _projectAccess.IsTenantAdministratorAsync(tenantId, resolver.Value, cancellationToken).ConfigureAwait(false);
    }
}
