// File: ApprovalAuthorizationService.cs
// The concrete IApprovalAuthorizationService, enforcing component-technical-specification.md §5's
// Security checklist: "Only a task's resolved assignee (or a role with override permission) can
// call ResolveAsync - enforced server-side against the assignee record, not the caller's claimed
// identity alone." Lives in Application (not Infrastructure) because it needs no concrete SDK of
// its own - it composes IAssigneeResolutionService (a port) and configured options, matching the
// Project structure convention's placement of use-case orchestration in Application/Services.

namespace AgentPlatform.ApprovalsHitl.Application.Services;

using Microsoft.Extensions.Options;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Options;
using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>The concrete <see cref="IApprovalAuthorizationService"/>.</summary>
public sealed class ApprovalAuthorizationService : IApprovalAuthorizationService
{
    private readonly IAssigneeResolutionService _assigneeResolver;
    private readonly ApprovalsHitlOptions _options;

    /// <summary>Creates the authorization service.</summary>
    /// <param name="assigneeResolver">Used to check both the task's own assignee rule and the configured override role.</param>
    /// <param name="options">Carries the configured override role name.</param>
    public ApprovalAuthorizationService(IAssigneeResolutionService assigneeResolver, IOptions<ApprovalsHitlOptions> options)
    {
        _assigneeResolver = assigneeResolver;
        _options = options.Value;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Check whether the resolver matches the task's own stored AssigneeRule.
    /// 2. If not, check whether the resolver holds the configured override role within the
    ///    task's owning tenant - "a role with override permission," per the Security checklist.
    /// 3. Authorized if either check passes.
    /// </remarks>
    public async Task<bool> CanResolveAsync(ApprovalTask task, Guid tenantId, UserId resolver, CancellationToken cancellationToken)
    {
        if (await _assigneeResolver.IsMemberAsync(task.AssigneeRule, tenantId, resolver, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        var overrideRule = AssigneeRule.Role(_options.OverrideRoleName);
        return await _assigneeResolver.IsMemberAsync(overrideRule, tenantId, resolver, cancellationToken).ConfigureAwait(false);
    }
}
