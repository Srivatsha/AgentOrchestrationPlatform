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
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>EF Core-backed <see cref="IApprovalTaskQuery"/>.</summary>
public sealed class EfApprovalTaskQuery : IApprovalTaskQuery
{
    private readonly ApprovalsHitlDbContext _db;
    private readonly IAssigneeResolutionService _assigneeResolver;

    private readonly IApprovalProjectAccess _projectAccess;

    /// <summary>Creates the query service.</summary>
    /// <param name="db">The tenant-scoped EF Core context.</param>
    /// <param name="assigneeResolver">Used to check role-based assignee membership per candidate task.</param>
    /// <param name="projectAccess">Project-membership scope; tasks of projects the caller cannot reach are excluded in the query.</param>
    public EfApprovalTaskQuery(ApprovalsHitlDbContext db, IAssigneeResolutionService assigneeResolver, IApprovalProjectAccess projectAccess)
    {
        _projectAccess = projectAccess;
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
    /// 1. Read the task through the tenant-filtered RunHistory join, as <see cref="GetByIdAsync"/> does, excluding a
    ///    task whose workflow's project the caller cannot reach (reported exactly like a missing task).
    /// 2. Keep it only if the caller resolved it, holds the override role, or matches its rule - the rule
    ///    <see cref="GetClosedVisibleToAsync"/> applies. A task the caller may not see is reported exactly
    ///    like one that does not exist.
    /// </remarks>
    public async Task<ApprovalTaskDetail?> GetByIdVisibleToAsync(ApprovalTaskId taskId, UserId userId)
    {
        var tenantId = _db.TenantContextAccessor.Current.Value;
        var scope = await _projectAccess.GetScopeAsync(tenantId, userId.Value, CancellationToken.None).ConfigureAwait(false);
        var record = await InScope(_db.ApprovalTasks, scope)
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
    /// 1. Read every Pending task visible to the ambient tenant and inside the caller's project scope (resolved through the
    ///    tenant-filtered RunHistory join, exactly as every other tenant-scoped read here does).
    /// 2. For each, check whether the candidate user matches its AssigneeRule - either directly
    ///    (a "user:" rule) or via role membership in the ambient tenant (a "role:" rule).
    /// 3. Return only the matches, newest-created first.
    /// </remarks>
    public async Task<IReadOnlyList<ApprovalTaskSummary>> GetPendingForAssigneeAsync(UserId userId)
    {
        var tenantId = _db.TenantContextAccessor.Current.Value;
        var pendingCode = ApprovalTaskStatus.Pending.ToCode();

        var scope = await _projectAccess.GetScopeAsync(tenantId, userId.Value, CancellationToken.None).ConfigureAwait(false);
        var pendingRecords = await InScope(_db.ApprovalTasks, scope)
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
        var scope = await _projectAccess.GetScopeAsync(tenantId, userId.Value, CancellationToken.None).ConfigureAwait(false);
        var records = await InScope(_db.ApprovalTasks, scope)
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

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the caller's project scope, whether they are a tenant administrator, and the assignee-rule strings that
    ///    name them ("user:&lt;id&gt;" plus "role:&lt;name&gt;" for every persona they hold in the tenant).
    /// 2. Build ONE query: Pending, in the tenant (RunHistory join), inside the project scope, and (unless administrator)
    ///    whose AssigneeRule is one of those strings. All filtering happens before the count.
    /// 3. Count it, then take the page with ORDER BY CreatedAt DESC, id and Skip/Take (OFFSET/FETCH).
    /// </remarks>
    public async Task<ApprovalTaskPage<ApprovalTaskSummary>> GetPendingForAssigneePageAsync(UserId userId, int page, int pageSize, ApprovalListFilter? filter = null)
    {
        var query = await PendingForAssigneeQueryAsync(userId, filter).ConfigureAwait(false);
        var (skip, take) = Window(page, pageSize);
        var total = await query.CountAsync().ConfigureAwait(false);
        var records = await query
            .OrderByDescending(t => t.CreatedAt)
            .ThenBy(t => t.ApprovalTaskId)
            .Skip(skip)
            .Take(take)
            .ToListAsync()
            .ConfigureAwait(false);

        var items = records
            .Select(r => new ApprovalTaskSummary(new ApprovalTaskId(r.ApprovalTaskId), new RunId(r.RunId), r.NodeId, r.SlaDeadline, r.CreatedAt))
            .ToList();
        return new ApprovalTaskPage<ApprovalTaskSummary>(items, total);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the caller's project scope, administrator status and the assignee-rule strings that name them (as the pending page does).
    /// 2. Build ONE query: Pending, in the tenant (RunHistory join), inside the project scope, and either assignable to the caller
    ///    (administrator, or a rule that names them) or belonging to a workflow whose project is non-null and reachable by the caller.
    ///    Tasks of unreachable projects are already excluded by the scope; project-less tasks need the assignee match.
    /// 3. Count it, then take the page with ORDER BY CreatedAt DESC, id and Skip/Take (OFFSET/FETCH).
    /// </remarks>
    public async Task<ApprovalTaskPage<ApprovalTaskSummary>> GetPendingTeamPageAsync(UserId userId, int page, int pageSize, ApprovalListFilter? filter = null)
    {
        var query = await PendingTeamQueryAsync(userId, filter).ConfigureAwait(false);
        var (skip, take) = Window(page, pageSize);
        var total = await query.CountAsync().ConfigureAwait(false);
        var records = await query
            .OrderByDescending(t => t.CreatedAt)
            .ThenBy(t => t.ApprovalTaskId)
            .Skip(skip)
            .Take(take)
            .ToListAsync()
            .ConfigureAwait(false);

        var items = records
            .Select(r => new ApprovalTaskSummary(new ApprovalTaskId(r.ApprovalTaskId), new RunId(r.RunId), r.NodeId, r.SlaDeadline, r.CreatedAt))
            .ToList();
        return new ApprovalTaskPage<ApprovalTaskSummary>(items, total);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the caller's project scope, administrator status and assignee-rule strings (as the pending page does).
    /// 2. Build ONE query: not Pending, in the tenant (RunHistory join), inside the project scope, and (unless
    ///    administrator) resolved by the caller or assigned to a rule that names them.
    /// 3. Count it, then take the page with ORDER BY closed-time DESC, id and Skip/Take (OFFSET/FETCH).
    /// </remarks>
    public async Task<ApprovalTaskPage<ApprovalTaskDetail>> GetClosedVisibleToPageAsync(UserId userId, int page, int pageSize, ApprovalListFilter? filter = null)
    {
        var query = await ClosedVisibleQueryAsync(userId, filter).ConfigureAwait(false);
        var (skip, take) = Window(page, pageSize);
        var total = await query.CountAsync().ConfigureAwait(false);
        var records = await query
            .OrderByDescending(t => t.ResolvedAt ?? t.CreatedAt)
            .ThenBy(t => t.ApprovalTaskId)
            .Skip(skip)
            .Take(take)
            .ToListAsync()
            .ConfigureAwait(false);

        return new ApprovalTaskPage<ApprovalTaskDetail>(records.Select(ToDetail).ToList(), total);
    }

    /// <summary>The assignee-rule strings that name a user in a tenant: "user:&lt;id&gt;" and "role:&lt;name&gt;" for each persona held.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The user.</param>
    /// <returns>The rule strings, so an AssigneeRule column can be matched in SQL instead of per task in memory.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the names of the roles the user holds in the tenant (one query).
    /// 2. Prefix each with "role:" and add the direct "user:" form (a Guid renders in lower case, as AssigneeRule.ToString writes it).
    /// </remarks>
    private async Task<List<string>> RuleKeysAsync(Guid tenantId, UserId userId)
    {
        var roleNames = await (
            from membership in _db.TenantUserRoles
            where membership.TenantId == tenantId && membership.UserId == userId.Value
            join role in _db.Roles on membership.RoleId equals role.RoleId
            select role.Name).ToListAsync().ConfigureAwait(false);
        var keys = roleNames.Select(n => "role:" + n).ToList();
        keys.Add("user:" + userId.Value.ToString());
        return keys;
    }

    /// <summary>Turns a 1-based page and size into Skip and Take counts, clamped to the 1..100 size range.</summary>
    /// <param name="page">The page (below 1 means 1).</param>
    /// <param name="pageSize">The size (clamped to 1..100).</param>
    private static (int Skip, int Take) Window(int page, int pageSize)
    {
        var take = Math.Clamp(pageSize, 1, 100);
        return ((int)Math.Min((long)(Math.Max(page, 1) - 1) * take, int.MaxValue), take);
    }

    /// <inheritdoc />
    /// <remarks>Steps: build the very query the pending page uses (see <see cref="PendingForAssigneeQueryAsync"/>) and COUNT it; no rows are loaded.</remarks>
    public async Task<int> CountPendingForAssigneeAsync(UserId userId, ApprovalListFilter? filter = null)
    {
        var query = await PendingForAssigneeQueryAsync(userId, filter).ConfigureAwait(false);
        return await query.CountAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>Steps: build the very query the team page uses (see <see cref="PendingTeamQueryAsync"/>) and COUNT it; no rows are loaded.</remarks>
    public async Task<int> CountPendingTeamAsync(UserId userId, ApprovalListFilter? filter = null)
    {
        var query = await PendingTeamQueryAsync(userId, filter).ConfigureAwait(false);
        return await query.CountAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>Steps: require the window start (never scan all history); build the closed-list query narrowed to Resolved tasks decided since the filter's instant (see <see cref="ClosedVisibleQueryAsync"/>); COUNT it and take the mean of creation-to-decision seconds in the database (null when empty).</remarks>
    public async Task<ApprovalDecisionStats> GetDecisionStatsAsync(UserId userId, ApprovalListFilter? filter)
    {
        if (filter?.DecidedSince is null)
        {
            // A full-history scan is never wanted here: the window start is required (the route validates and bounds it).
            throw new ArgumentException("The decision stats need a window start (DecidedSince).", nameof(filter));
        }

        var query = await ClosedVisibleQueryAsync(userId, filter).ConfigureAwait(false);
        var count = await query.CountAsync().ConfigureAwait(false);
        if (count == 0)
        {
            return new ApprovalDecisionStats(0, null);
        }

        var average = await query.AverageAsync(t => (double?)EF.Functions.DateDiffSecond(t.CreatedAt, t.ResolvedAt!.Value)).ConfigureAwait(false);
        return new ApprovalDecisionStats(count, average);
    }

    /// <summary>The ONE query behind the closed list and the decision stats: not Pending, in the tenant, inside the project scope, and (unless administrator) resolved by the caller or assigned by a rule that names them; narrowed by the filter.</summary>
    /// <param name="userId">The caller.</param>
    /// <param name="filter">Optional narrowing; DecidedSince keeps only Resolved tasks decided at or after it.</param>
    /// <returns>The unordered, unpaged query.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the project scope, administrator status and the assignee-rule strings.
    /// 2. Filter closed tasks of the tenant inside the scope; unless administrator keep those resolved by the caller or assigned by a rule that names them.
    /// 3. Apply the project and decided-since narrowing.
    /// </remarks>
    private async Task<IQueryable<ApprovalTaskRecord>> ClosedVisibleQueryAsync(UserId userId, ApprovalListFilter? filter)
    {
        var tenantId = _db.TenantContextAccessor.Current.Value;
        var pendingCode = ApprovalTaskStatus.Pending.ToCode();
        var scope = await _projectAccess.GetScopeAsync(tenantId, userId.Value, CancellationToken.None).ConfigureAwait(false);
        var isOverride = await HoldsOverrideRoleAsync(tenantId, userId).ConfigureAwait(false);
        var rules = isOverride ? new List<string>() : await RuleKeysAsync(tenantId, userId).ConfigureAwait(false);
        var caller = userId.Value;

        var query = InScope(_db.ApprovalTasks, scope)
            .Where(t => t.Status != pendingCode && _db.RunHistory.Any(rh => rh.RunId == t.RunId));
        if (!isOverride)
        {
            query = query.Where(t => t.ResolvedBy == caller || rules.Contains(t.AssigneeRule));
        }

        return ApplyFilter(query, filter);
    }

    /// <summary>Applies the optional project, SLA and decided-since narrowing to a query (the same code for lists and counts).</summary>
    /// <param name="query">The scoped query.</param>
    /// <param name="filter">The filter, or null for none.</param>
    /// <returns>The narrowed query.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Project: keep tasks whose run's workflow version belongs to a workflow of that project.
    /// 2. SLA (pending lists): Overdue keeps deadlines before now; DueSoon keeps deadlines from now up to 24 hours ahead.
    /// 3. DecidedSince (closed list): keep Resolved tasks with ResolvedAt at or after the instant.
    /// </remarks>
    private IQueryable<ApprovalTaskRecord> ApplyFilter(IQueryable<ApprovalTaskRecord> query, ApprovalListFilter? filter)
    {
        if (filter is null)
        {
            return query;
        }

        if (filter.ProjectId is { } projectId)
        {
            query = query.Where(t => _db.RunHistory.Any(rh => rh.RunId == t.RunId
                && _db.WorkflowVersions.Any(v => v.WorkflowVersionId == rh.WorkflowVersionId
                    && _db.WorkflowDefinitions.Any(d => d.WorkflowId == v.WorkflowId && d.ProjectId == projectId))));
        }

        var now = DateTime.UtcNow;
        if (filter.Sla == ApprovalSlaFilter.Overdue)
        {
            query = query.Where(t => t.SlaDeadline < now);
        }
        else if (filter.Sla == ApprovalSlaFilter.DueSoon)
        {
            var horizon = now.AddHours(24);
            query = query.Where(t => t.SlaDeadline >= now && t.SlaDeadline < horizon);
        }

        if (filter.DecidedSince is { } since)
        {
            var resolvedCode = ApprovalTaskStatus.Resolved.ToCode();
            query = query.Where(t => t.Status == resolvedCode && t.ResolvedAt != null && t.ResolvedAt >= since);
        }

        return query;
    }

    /// <summary>The ONE query behind the caller's pending list and its count: Pending, in the tenant, inside the caller's project scope, and (unless administrator) assigned by a rule that names them.</summary>
    /// <param name="userId">The caller.</param>
    /// <returns>The unordered, unpaged query.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the project scope, administrator status and the assignee-rule strings.
    /// 2. Filter Pending tasks of the tenant (RunHistory join) inside the scope; unless administrator, keep those whose AssigneeRule names the caller.
    /// </remarks>
    private async Task<IQueryable<ApprovalTaskRecord>> PendingForAssigneeQueryAsync(UserId userId, ApprovalListFilter? filter)
    {
        var tenantId = _db.TenantContextAccessor.Current.Value;
        var pendingCode = ApprovalTaskStatus.Pending.ToCode();
        var scope = await _projectAccess.GetScopeAsync(tenantId, userId.Value, CancellationToken.None).ConfigureAwait(false);
        var isOverride = await HoldsOverrideRoleAsync(tenantId, userId).ConfigureAwait(false);
        var rules = isOverride ? new List<string>() : await RuleKeysAsync(tenantId, userId).ConfigureAwait(false);

        var query = InScope(_db.ApprovalTasks, scope)
            .Where(t => t.Status == pendingCode && _db.RunHistory.Any(rh => rh.RunId == t.RunId));
        if (!isOverride)
        {
            query = query.Where(t => rules.Contains(t.AssigneeRule));
        }

        return ApplyFilter(query, filter);
    }

    /// <summary>The ONE query behind the team pending list and its count: the caller's own plus every Pending task of a reachable project.</summary>
    /// <param name="userId">The caller.</param>
    /// <returns>The unordered, unpaged query.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the project scope, administrator status and the assignee-rule strings.
    /// 2. Filter Pending tasks of the tenant inside the scope; unless administrator, keep those assignable to the caller or whose workflow has a non-null project the caller can reach.
    /// </remarks>
    private async Task<IQueryable<ApprovalTaskRecord>> PendingTeamQueryAsync(UserId userId, ApprovalListFilter? filter)
    {
        var tenantId = _db.TenantContextAccessor.Current.Value;
        var pendingCode = ApprovalTaskStatus.Pending.ToCode();
        var scope = await _projectAccess.GetScopeAsync(tenantId, userId.Value, CancellationToken.None).ConfigureAwait(false);
        var isOverride = await HoldsOverrideRoleAsync(tenantId, userId).ConfigureAwait(false);
        var rules = isOverride ? new List<string>() : await RuleKeysAsync(tenantId, userId).ConfigureAwait(false);
        var unrestricted = scope.Unrestricted;
        var allowed = scope.ProjectIds.ToList();

        var query = InScope(_db.ApprovalTasks, scope)
            .Where(t => t.Status == pendingCode && _db.RunHistory.Any(rh => rh.RunId == t.RunId));
        if (!isOverride)
        {
            query = query.Where(t => rules.Contains(t.AssigneeRule)
                || _db.RunHistory.Any(rh => rh.RunId == t.RunId
                    && _db.WorkflowVersions.Any(v => v.WorkflowVersionId == rh.WorkflowVersionId
                        && _db.WorkflowDefinitions.Any(d => d.WorkflowId == v.WorkflowId
                            && d.ProjectId != null && (unrestricted || allowed.Contains(d.ProjectId.Value))))));
        }

        return ApplyFilter(query, filter);
    }

    /// <summary>
    /// Restricts a task query to the caller's project scope, inside the query (so a page or window is never
    /// cut before the filter). A task is hidden only when its workflow HAS a project the caller cannot reach;
    /// a task whose workflow has no project is unchanged, and an unrestricted scope (Admin) filters nothing.
    /// </summary>
    /// <param name="tasks">The task query to restrict.</param>
    /// <param name="scope">The caller's project scope.</param>
    /// <returns>The restricted query.</returns>
    private IQueryable<ApprovalTaskRecord> InScope(IQueryable<ApprovalTaskRecord> tasks, ApprovalProjectScope scope)
    {
        if (scope.Unrestricted)
        {
            return tasks;
        }

        var allowed = scope.ProjectIds.ToList();
        return tasks.Where(t => !_db.RunHistory.Any(rh => rh.RunId == t.RunId
            && _db.WorkflowVersions.Any(v => v.WorkflowVersionId == rh.WorkflowVersionId
                && _db.WorkflowDefinitions.Any(d => d.WorkflowId == v.WorkflowId
                    && d.ProjectId != null && !allowed.Contains(d.ProjectId.Value)))));
    }

    /// <summary>Whether the user is a tenant administrator (personas.manage via the database personas) in the tenant.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The user.</param>
    private Task<bool> HoldsOverrideRoleAsync(Guid tenantId, UserId userId) =>
        _projectAccess.IsTenantAdministratorAsync(tenantId, userId.Value, CancellationToken.None);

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
