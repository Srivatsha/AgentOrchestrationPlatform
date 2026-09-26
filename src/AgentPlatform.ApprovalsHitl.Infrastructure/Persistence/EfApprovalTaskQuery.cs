// File: EfApprovalTaskQuery.cs
// The concrete IApprovalTaskQuery - the read-only dashboard/inbox path, kept entirely separate
// from EfApprovalTaskStore (ISP: component-technical-specification.md §5's "the read path never
// depends on resolution logic"). Every query here resolves through the tenant-filtered
// `_db.RunHistory` DbSet first, exactly like EfApprovalTaskStore - see ApprovalsHitlDbContext.cs's
// header.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>EF Core-backed <see cref="IApprovalTaskQuery"/>.</summary>
public sealed class EfApprovalTaskQuery : IApprovalTaskQuery
{
    private readonly ApprovalsHitlDbContext _db;
    private readonly IAssigneeResolutionService _assigneeResolver;

    /// <summary>Creates the query service.</summary>
    /// <param name="db">The tenant-scoped EF Core context.</param>
    /// <param name="assigneeResolver">Used to check role-based assignee membership per candidate task.</param>
    public EfApprovalTaskQuery(ApprovalsHitlDbContext db, IAssigneeResolutionService assigneeResolver)
    {
        _db = db;
        _assigneeResolver = assigneeResolver;
    }

    /// <inheritdoc />
    public async Task<ApprovalTaskDetail?> GetByIdAsync(ApprovalTaskId taskId)
    {
        var record = await _db.ApprovalTasks
            .Where(t => t.ApprovalTaskId == taskId.Value && _db.RunHistory.Any(rh => rh.RunId == t.RunId))
            .SingleOrDefaultAsync()
            .ConfigureAwait(false);

        return record is null ? null : ToDetail(record);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read every Pending task visible to the ambient tenant (resolved through the
    ///    tenant-filtered RunHistory join, exactly as every other tenant-scoped read here does).
    /// 2. For each, check whether the candidate user matches its AssigneeRule - either directly
    ///    (a "user:" rule) or via role membership in the ambient tenant (a "role:" rule).
    /// 3. Return only the matches, newest-created first.
    /// </remarks>
    public async Task<IReadOnlyList<ApprovalTaskSummary>> GetPendingForAssigneeAsync(UserId userId)
    {
        var tenantId = _db.TenantContextAccessor.Current.Value;
        var pendingCode = ApprovalTaskStatus.Pending.ToCode();

        var pendingRecords = await _db.ApprovalTasks
            .Where(t => t.Status == pendingCode && _db.RunHistory.Any(rh => rh.RunId == t.RunId))
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync()
            .ConfigureAwait(false);

        var summaries = new List<ApprovalTaskSummary>();
        foreach (var record in pendingRecords)
        {
            var rule = AssigneeRule.Parse(record.AssigneeRule);
            var isMember = await _assigneeResolver.IsMemberAsync(rule, tenantId, userId, CancellationToken.None).ConfigureAwait(false);
            if (isMember)
            {
                summaries.Add(new ApprovalTaskSummary(new ApprovalTaskId(record.ApprovalTaskId), new RunId(record.RunId), record.NodeId, record.SlaDeadline, record.CreatedAt));
            }
        }

        return summaries;
    }

    /// <summary>Maps one EF-mapped <see cref="ApprovalTaskRecord"/> to its full read-side <see cref="ApprovalTaskDetail"/>.</summary>
    /// <param name="record">The record read back from the database.</param>
    private static ApprovalTaskDetail ToDetail(ApprovalTaskRecord record) => new(
        new ApprovalTaskId(record.ApprovalTaskId),
        new RunId(record.RunId),
        record.NodeId,
        record.AssigneeRule,
        ApprovalTaskStatusExtensions.ParseCode(record.Status),
        record.SlaDeadline,
        record.CreatedAt,
        record.ResolvedBy is { } resolvedBy ? new UserId(resolvedBy) : null,
        record.Decision is { } decision ? ApprovalDecisionExtensions.ParseCode(decision) : null,
        record.Comment,
        record.ResolvedAt);
}
