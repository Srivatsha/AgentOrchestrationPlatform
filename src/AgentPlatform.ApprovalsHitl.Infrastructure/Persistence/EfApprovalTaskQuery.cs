// File: EfApprovalTaskQuery.cs
// The concrete IApprovalTaskQuery - the read-only dashboard/inbox path, kept entirely separate
// from EfApprovalTaskStore (ISP: component-technical-specification.md §5's "the read path never
// depends on resolution logic"). Every query here resolves through the tenant-filtered
// `_db.RunHistory` DbSet first, exactly like EfApprovalTaskStore - see ApprovalsHitlDbContext.cs's
// header.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Application.Options;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>EF Core-backed <see cref="IApprovalTaskQuery"/>.</summary>
public sealed class EfApprovalTaskQuery : IApprovalTaskQuery
{
    private readonly ApprovalsHitlDbContext _db;
    private readonly IAssigneeResolutionService _assigneeResolver;

    private readonly ApprovalsHitlOptions _options;

    /// <summary>Creates the query service.</summary>
    /// <param name="db">The tenant-scoped EF Core context.</param>
    /// <param name="assigneeResolver">Used to check role-based assignee membership per candidate task.</param>
    /// <param name="options">Supplies the override role name.</param>
    public EfApprovalTaskQuery(ApprovalsHitlDbContext db, IAssigneeResolutionService assigneeResolver, IOptions<ApprovalsHitlOptions> options)
    {
        _db = db;
        _assigneeResolver = assigneeResolver;
        _options = options.Value;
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
    /// 1. Read the task through the tenant-filtered RunHistory join, as <see cref="GetByIdAsync"/> does.
    /// 2. Keep it only if the caller resolved it, holds the override role, or matches its rule - the rule
    ///    <see cref="GetClosedVisibleToAsync"/> applies. A task the caller may not see is reported exactly
    ///    like one that does not exist.
    /// </remarks>
    public async Task<ApprovalTaskDetail?> GetByIdVisibleToAsync(ApprovalTaskId taskId, UserId userId)
    {
        var tenantId = _db.TenantContextAccessor.Current.Value;
        var record = await _db.ApprovalTasks
            .Where(t => t.ApprovalTaskId == taskId.Value && _db.RunHistory.Any(rh => rh.RunId == t.RunId))
            .SingleOrDefaultAsync()
            .ConfigureAwait(false);

        if (record is null)
        {
            return null;
        }

        var allowed = record.ResolvedBy == userId.Value
            || await HoldsOverrideRoleAsync(tenantId, userId).ConfigureAwait(false)
            || await _assigneeResolver.IsMemberAsync(AssigneeRule.Parse(record.AssigneeRule), tenantId, userId, CancellationToken.None).ConfigureAwait(false);
        return allowed ? ToDetail(record) : null;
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
        var isOverride = await HoldsOverrideRoleAsync(tenantId, userId).ConfigureAwait(false);
        foreach (var record in pendingRecords)
        {
            var rule = AssigneeRule.Parse(record.AssigneeRule);
            var isMember = isOverride || await _assigneeResolver.IsMemberAsync(rule, tenantId, userId, CancellationToken.None).ConfigureAwait(false);
            if (isMember)
            {
                summaries.Add(new ApprovalTaskSummary(new ApprovalTaskId(record.ApprovalTaskId), new RunId(record.RunId), record.NodeId, record.SlaDeadline, record.CreatedAt));
            }
        }

        return summaries;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the newest closed (non-Pending) tasks of the caller's tenant - the RunHistory join is
    ///    the tenant filter, so another tenant's tasks never appear.
    /// 2. Keep a task if the caller resolved it, holds the override role, or matches its rule.
    /// 3. Stop at the requested limit.
    /// </remarks>
    public async Task<IReadOnlyList<ApprovalTaskDetail>> GetClosedVisibleToAsync(UserId userId, int limit)
    {
        var tenantId = _db.TenantContextAccessor.Current.Value;
        var pendingCode = ApprovalTaskStatus.Pending.ToCode();
        var take = Math.Clamp(limit, 1, 200);

        // Over-read a bounded window, then filter by visibility in memory: the rule check is a
        // per-task role lookup, and the window keeps the cost bounded however many tasks exist.
        var records = await _db.ApprovalTasks
            .Where(t => t.Status != pendingCode && _db.RunHistory.Any(rh => rh.RunId == t.RunId))
            .OrderByDescending(t => t.ResolvedAt ?? t.CreatedAt)
            .Take(take * 4)
            .ToListAsync()
            .ConfigureAwait(false);

        var isOverride = await HoldsOverrideRoleAsync(tenantId, userId).ConfigureAwait(false);
        var visible = new List<ApprovalTaskDetail>();
        foreach (var record in records)
        {
            var allowed = isOverride
                || record.ResolvedBy == userId.Value
                || await _assigneeResolver.IsMemberAsync(AssigneeRule.Parse(record.AssigneeRule), tenantId, userId, CancellationToken.None).ConfigureAwait(false);
            if (allowed)
            {
                visible.Add(ToDetail(record));
                if (visible.Count == take)
                {
                    break;
                }
            }
        }

        return visible;
    }

    /// <summary>Whether the user holds the configured override role (default Admin) in the tenant.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The user.</param>
    private Task<bool> HoldsOverrideRoleAsync(Guid tenantId, UserId userId) =>
        _assigneeResolver.IsMemberAsync(AssigneeRule.Role(_options.OverrideRoleName), tenantId, userId, CancellationToken.None);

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
