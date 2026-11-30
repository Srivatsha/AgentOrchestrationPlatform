// File: InProcessApprovalCountReader.cs
// Implements the Gateway's IApprovalCountReader in process over the Approvals query. WHO is counted comes only from the
// validated caller principal (never a request value); the tenant is the ambient one the Approvals query already filters by.
// Each count is the COUNT of the very query behind the matching list, so project access and the assignee rule apply and
// tasks of projects the caller cannot reach are never counted.

namespace AgentPlatform.PlatformApi.InProcess;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Principals;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using GatewayExceptions = AgentPlatform.WebApiGateway.Domain.Exceptions;
using HitlApplication = AgentPlatform.ApprovalsHitl.Application.Interfaces;
using HitlIds = AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using HitlModels = AgentPlatform.ApprovalsHitl.Application.Models;

/// <summary>Counts the caller's pending approval tasks through the Approvals query.</summary>
public sealed class InProcessApprovalCountReader : IApprovalCountReader
{
    private readonly HitlApplication.IApprovalTaskQuery _query;
    private readonly ICallerPrincipalAccessor _principal;

    /// <summary>Creates the reader.</summary>
    /// <param name="query">The Approvals task query.</param>
    /// <param name="principal">The request's resolved principal.</param>
    public InProcessApprovalCountReader(HitlApplication.IApprovalTaskQuery query, ICallerPrincipalAccessor principal)
    {
        _query = query;
        _principal = principal;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Take the user from the validated user principal; any other principal is refused.
    /// 2. COUNT the Inbox query and the Team query for that user (no rows loaded).
    /// </remarks>
    public async Task<ApprovalTaskCounts> CountAsync(CancellationToken cancellationToken = default)
    {
        if (_principal.Current is not { Kind: PrincipalKind.User, UserId: { } id })
        {
            throw new GatewayExceptions.ApprovalNotPermittedException("(no user principal)");
        }

        var userId = new HitlIds.UserId(id);
        var inbox = await _query.CountPendingForAssigneeAsync(userId).ConfigureAwait(false);
        var team = await _query.CountPendingTeamAsync(userId).ConfigureAwait(false);
        return new ApprovalTaskCounts(inbox, team);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Take the user from the validated user principal; any other principal is refused.
    /// 2. Build the project filter (null = all projects) and COUNT the Inbox, Team, Overdue (Inbox narrowed to past SLA) and DueSoon (Inbox narrowed to the next 24 hours) queries.
    /// 3. Read the decision stats of the completed list narrowed to decisions since the window start (count and mean seconds).
    /// </remarks>
    public async Task<ApprovalTaskSummaryCounts> SummaryAsync(Guid? projectId, DateTime decidedSince, CancellationToken cancellationToken = default)
    {
        if (_principal.Current is not { Kind: PrincipalKind.User, UserId: { } id })
        {
            throw new GatewayExceptions.ApprovalNotPermittedException("(no user principal)");
        }

        var userId = new HitlIds.UserId(id);
        var all = new HitlModels.ApprovalListFilter(projectId);
        var inbox = await _query.CountPendingForAssigneeAsync(userId, all).ConfigureAwait(false);
        var team = await _query.CountPendingTeamAsync(userId, all).ConfigureAwait(false);
        var overdue = await _query.CountPendingForAssigneeAsync(userId, all with { Sla = HitlModels.ApprovalSlaFilter.Overdue }).ConfigureAwait(false);
        var dueSoon = await _query.CountPendingForAssigneeAsync(userId, all with { Sla = HitlModels.ApprovalSlaFilter.DueSoon }).ConfigureAwait(false);
        var stats = await _query.GetDecisionStatsAsync(userId, all with { DecidedSince = decidedSince }).ConfigureAwait(false);
        return new ApprovalTaskSummaryCounts(inbox, team, overdue, dueSoon, stats.Count, stats.AverageSeconds);
    }
}
