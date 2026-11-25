// File: EfApprovalTaskStore.cs
// The concrete IApprovalTaskStore - and the single most important file in this chunk. Every
// tenant-scoped method resolves through the tenant-filtered `_db.RunHistory` DbSet first (see
// ApprovalsHitlDbContext.cs's file header for the full account of why), and TryResolveAsync is a
// single, atomic ExecuteUpdateAsync statement - never a load-mutate-SaveChanges sequence - so a
// genuinely concurrent double call can only ever produce rowsAffected in {0, 1} for each caller,
// with the database's own row-level locking (not application code) deciding which caller gets the
// 1. This is what closes the double-resolve race at the database level, exactly as
// component-technical-specification.md §5 and data-engineer-agent.md's "Atomic transactions"
// section both require.
//
// InsertAsync does not pre-check that RunId resolves to a real, tenant-visible RunHistory row
// before inserting: unlike build-credential-broker's externally-facing, deny-by-default security
// boundary, CreateAsync's only real caller is the trusted internal orchestration engine that just
// created (or already knows) the RunId it is pausing on - the real, already-migrated
// NOT NULL FOREIGN KEY REFERENCES execution.RunHistory(RunId) constraint on hitl.ApprovalTasks
// itself (data-model-specification.md §4.4) is the backstop for a malformed caller, surfacing as a
// real DbUpdateException rather than a bespoke pre-check exception type - a deliberate scope
// decision, not an oversight.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

using System.Collections.Concurrent;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;
using AgentPlatform.Observability.Application.Telemetry;

/// <summary>EF Core-backed <see cref="IApprovalTaskStore"/>.</summary>
public sealed class EfApprovalTaskStore : IApprovalTaskStore
{
    private readonly ApprovalsHitlDbContext _db;
    private readonly ILogger _logger;

    /// <summary>Task ids already reported as unreadable, so a bad row is logged once per process, not once per sweep (rate limit). Capped so it cannot grow without bound.</summary>
    private static readonly ConcurrentDictionary<Guid, byte> ReportedUnreadable = new();

    /// <summary>Upper bound on remembered unreadable task ids; past it the set is cleared and reporting starts over.</summary>
    private const int MaxReportedUnreadable = 1000;

    /// <summary>Creates the store.</summary>
    /// <param name="db">The tenant-scoped (for request-path methods) EF Core context.</param>
    /// <param name="logger">Logger for skipped unreadable rows; optional so existing callers and tests still construct the store with the context alone.</param>
    public EfApprovalTaskStore(ApprovalsHitlDbContext db, ILogger<EfApprovalTaskStore>? logger = null)
    {
        _db = db;
        _logger = logger ?? NullLogger<EfApprovalTaskStore>.Instance;
    }

    /// <inheritdoc />
    public async Task InsertAsync(ApprovalTask task)
    {
        var record = new ApprovalTaskRecord
        {
            ApprovalTaskId = task.ApprovalTaskId.Value,
            RunId = task.RunId.Value,
            NodeId = task.NodeId,
            Status = task.Status.ToCode(),
            AssigneeRule = task.AssigneeRule.ToString(),
            SlaDeadline = task.SlaDeadline.UtcDateTime,
            CreatedAt = task.CreatedAt.UtcDateTime,
        };

        _db.ApprovalTasks.Add(record);
        await _db.SaveChangesAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Query hitl.ApprovalTasks by ApprovalTaskId, ANDed with an EXISTS subquery against the
    ///    tenant-filtered `_db.RunHistory` DbSet joined on RunId - the ambient tenant's filter
    ///    applies automatically to that subquery reference, so a task belonging to a different
    ///    tenant is indistinguishable from one that plain doesn't exist.
    /// 2. A miss returns null - both "genuinely doesn't exist" and "wrong tenant" cases collapse
    ///    to the same result, by design (see ApprovalTaskNotFoundException.cs's header).
    /// </remarks>
    public async Task<ApprovalTask?> FindByIdAsync(ApprovalTaskId taskId)
    {
        var record = await _db.ApprovalTasks
            .Where(t => t.ApprovalTaskId == taskId.Value && _db.RunHistory.Any(rh => rh.RunId == t.RunId))
            .SingleOrDefaultAsync()
            .ConfigureAwait(false);

        return record is null ? null : ToDomain(record);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Run ONE atomic UPDATE ... WHERE ApprovalTaskId = @id AND Status = 'Pending' AND EXISTS
    ///    (tenant-filtered RunHistory join) via ExecuteUpdateAsync - never a load-then-SaveChanges
    ///    sequence. SQL Server's own row-level locking on this single statement is what genuinely
    ///    closes the race: two concurrent callers racing this exact statement against the same row
    ///    can never both see rowsAffected = 1.
    /// 2. If rowsAffected = 1, this call won the race - return Resolved.
    /// 3. Otherwise, a single diagnostic-only follow-up read (not a mutation, so it cannot
    ///    reintroduce the race the step above already fully resolved) distinguishes "the row
    ///    exists in my tenant but was already Resolved" (AlreadyResolved) from "no such row is
    ///    visible to my tenant at all" (NotFound).
    /// </remarks>
    public async Task<ApprovalResolutionOutcome> TryResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment, DateTimeOffset resolvedAt)
    {
        var rowsAffected = await _db.ApprovalTasks
            .Where(t => t.ApprovalTaskId == taskId.Value
                     && t.Status == ApprovalTaskStatus.Pending.ToCode()
                     && _db.RunHistory.Any(rh => rh.RunId == t.RunId))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(t => t.Status, ApprovalTaskStatus.Resolved.ToCode())
                .SetProperty(t => t.ResolvedBy, resolver.Value)
                .SetProperty(t => t.Decision, decision.ToCode())
                .SetProperty(t => t.Comment, comment)
                .SetProperty(t => t.ResolvedAt, resolvedAt.UtcDateTime))
            .ConfigureAwait(false);

        if (rowsAffected == 1)
        {
            await RecordApprovalWaitAsync(taskId, decision, resolvedAt).ConfigureAwait(false);
            return ApprovalResolutionOutcome.Resolved;
        }

        var visibleToTenant = await _db.ApprovalTasks
            .Where(t => t.ApprovalTaskId == taskId.Value && _db.RunHistory.Any(rh => rh.RunId == t.RunId))
            .AnyAsync()
            .ConfigureAwait(false);

        return visibleToTenant ? ApprovalResolutionOutcome.AlreadyResolved : ApprovalResolutionOutcome.NotFound;
    }

    /// <summary>
    /// Records the approval-wait metric (time from creation to decision) after a successful resolve.
    /// </summary>
    /// <param name="taskId">The task that was just resolved.</param>
    /// <param name="decision">The decision; its code (a small fixed set) is the metric's outcome tag.</param>
    /// <param name="resolvedAt">When it was resolved.</param>
    /// <remarks>
    /// Steps:
    /// 1. Read the task's creation time (a second, tiny query, because the atomic UPDATE returns no row).
    /// 2. Record the wait with the decision as the only tag (no task, run or user id).
    /// 3. A failure here is swallowed: a metric must never undo or fail a resolution that already committed.
    /// </remarks>
    private async Task RecordApprovalWaitAsync(ApprovalTaskId taskId, ApprovalDecision decision, DateTimeOffset resolvedAt)
    {
        try
        {
            var created = await _db.ApprovalTasks
                .Where(t => t.ApprovalTaskId == taskId.Value)
                .Select(t => (DateTime?)t.CreatedAt)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
            if (created is { } createdAt)
            {
                PlatformTelemetry.RecordApprovalWait(decision.ToCode(), resolvedAt.UtcDateTime - DateTime.SpecifyKind(createdAt, DateTimeKind.Utc));
            }
        }
        catch (Exception)
        {
            // Telemetry only.
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// A read, not a write: returns the oldest still-Pending task for this run and node. Only rows with
    /// Status = Pending match, and the RunHistory join (tenant filtered by the ambient tenant) means
    /// another tenant's run id matches nothing - the caller sees null, exactly as if no task existed.
    /// </remarks>
    public async Task<ApprovalTask?> FindPendingForNodeAsync(RunId runId, string nodeId)
    {
        var pending = ApprovalTaskStatus.Pending.ToCode();
        var record = await _db.ApprovalTasks
            .Where(t => t.RunId == runId.Value && t.NodeId == nodeId && t.Status == pending
                     && _db.RunHistory.Any(rh => rh.RunId == t.RunId))
            .OrderBy(t => t.CreatedAt)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);
        return record is null ? null : ToDomain(record);
    }

    /// <inheritdoc />
    public async Task<int> CancelPendingForRunAsync(RunId runId, DateTimeOffset cancelledAt)
    {
        return await _db.ApprovalTasks
            .Where(t => t.RunId == runId.Value
                     && t.Status == ApprovalTaskStatus.Pending.ToCode()
                     && _db.RunHistory.Any(rh => rh.RunId == t.RunId))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(t => t.Status, ApprovalTaskStatus.Cancelled.ToCode())
                .SetProperty(t => t.ResolvedAt, cancelledAt.UtcDateTime))
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Query hitl.ApprovalTasks directly - no RunHistory join, since this is a system-level,
    ///    cross-tenant read and neither ApprovalTasks nor SlaEscalations implements IHasTenant
    ///    (see ApprovalsHitlDbContext.cs's header): there is no filter here to bypass.
    /// 2. Filter to Status = Pending and SlaDeadline in the past as of asOf.
    /// 3. Exclude any task that already has at least one SlaEscalations row - "not yet escalated,"
    ///    per this chunk's own escalate-once policy (see SlaMonitorSweepService.cs).
    /// 4. Map each row to the domain one by one. A row that cannot be read (for example an AssigneeRule
    ///    that does not parse, such as "any") is skipped and logged once per process with its task id
    ///    only, so one bad row never stops the sweep for the good ones.
    /// </remarks>
    public async Task<IReadOnlyList<ApprovalTask>> GetBreachedUnescalatedPendingTasksAsync(DateTimeOffset asOf)
    {
        var pendingCode = ApprovalTaskStatus.Pending.ToCode();
        var records = await _db.ApprovalTasks
            .Where(t => t.Status == pendingCode
                     && t.SlaDeadline < asOf.UtcDateTime
                     && !_db.SlaEscalations.Any(e => e.ApprovalTaskId == t.ApprovalTaskId))
            .ToListAsync()
            .ConfigureAwait(false);

        var tasks = new List<ApprovalTask>(records.Count);
        foreach (var record in records)
        {
            try
            {
                tasks.Add(ToDomain(record));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ReportUnreadable(record.ApprovalTaskId, ex);
            }
        }

        return tasks;
    }

    /// <summary>Logs, at most once per process per task id, that a pending task row could not be read and was skipped.</summary>
    /// <param name="approvalTaskId">The unreadable task's id (the only identifier logged; no assignee text, no run id).</param>
    /// <param name="ex">The mapping failure; only its type name is logged.</param>
    /// <remarks>
    /// Steps:
    /// 1. When the remembered set is full, clear it (bounded memory).
    /// 2. Log a warning only when this task id was not already reported.
    /// </remarks>
    private void ReportUnreadable(Guid approvalTaskId, Exception ex)
    {
        if (ReportedUnreadable.Count >= MaxReportedUnreadable)
        {
            ReportedUnreadable.Clear();
        }

        if (ReportedUnreadable.TryAdd(approvalTaskId, 0))
        {
            _logger.LogWarning("SLA sweep skipped approval task {ApprovalTaskId}: its stored row cannot be read ({FailureType}). Fix or cancel the row; it is not escalated until then.", approvalTaskId, ex.GetType().Name);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read execution.RunHistory.TenantId for the given RunId with IgnoreQueryFilters() -
    ///    this method is called from both the request-scoped path (where the ambient tenant is
    ///    already known to match, since the caller already resolved the task through the filtered
    ///    DbSet) and the SLA sweep (which has no ambient tenant at all) - see this class's own
    ///    file header and ApprovalsHitlDbContext.cs's for the full reasoning.
    /// </remarks>
    // TENANT-ISOLATION-OVERRIDE: this is a system-level lookup of a run's OWN tenant, called with
    // no ambient tenant context from the SLA sweep (and redundantly-but-harmlessly from the
    // request path, where the caller already proved tenant membership via a prior filtered read) -
    // it is not a cross-tenant data leak, since the caller already holds (or is establishing) the
    // RunId legitimately.
    public async Task<Guid> GetOwningTenantIdAsync(RunId runId)
    {
        var tenantId = await _db.RunHistory
            // TENANT-ISOLATION-OVERRIDE: resolves a run's own tenant for the SLA sweep, which has no ambient tenant; see this method's comment.
            .IgnoreQueryFilters()
            .Where(rh => rh.RunId == runId.Value)
            .Select(rh => rh.TenantId)
            .SingleAsync()
            .ConfigureAwait(false);

        return tenantId.Value;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Join the tenant-filtered RunHistory to its workflow version and the tenant-filtered definition.
    /// 2. Return the definition's ProjectId (null when unassigned or unresolved).
    /// </remarks>
    public async Task<Guid?> GetProjectIdAsync(RunId runId)
    {
        return await (from rh in _db.RunHistory
                      join v in _db.WorkflowVersions on rh.WorkflowVersionId equals v.WorkflowVersionId
                      join d in _db.WorkflowDefinitions on v.WorkflowId equals d.WorkflowId
                      where rh.RunId == runId.Value
                      select d.ProjectId)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Ignore the ambient tenant filters (the sweep has none) and constrain run AND definition to the explicit tenant instead.
    /// 2. Select the definition's ProjectId as a one-element row so "no row" (NotFound) differs from "row with null" (NoProject).
    /// 3. Map to NotFound / NoProject / Project(id).
    /// </remarks>
    public async Task<AgentPlatform.ApprovalsHitl.Application.Models.RunProjectLookup> GetProjectIdForTenantAsync(RunId runId, Guid tenantId)
    {
        var tenant = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(tenantId);
        var rows = await (from rh in _db.RunHistory.IgnoreQueryFilters() // TENANT-ISOLATION-OVERRIDE: explicit tenant constraint in the where clause; the sweep has no ambient tenant.
                      join v in _db.WorkflowVersions on rh.WorkflowVersionId equals v.WorkflowVersionId
                      join d in _db.WorkflowDefinitions.IgnoreQueryFilters() on v.WorkflowId equals d.WorkflowId // TENANT-ISOLATION-OVERRIDE: explicit tenant constraint in the where clause.
                      where rh.RunId == runId.Value && rh.TenantId == tenant && d.TenantId == tenant
                      select d.ProjectId)
            .Take(1)
            .ToListAsync()
            .ConfigureAwait(false);

        if (rows.Count == 0)
        {
            return AgentPlatform.ApprovalsHitl.Application.Models.RunProjectLookup.NotFound;
        }

        return rows[0] is { } projectId
            ? AgentPlatform.ApprovalsHitl.Application.Models.RunProjectLookup.InProject(projectId)
            : AgentPlatform.ApprovalsHitl.Application.Models.RunProjectLookup.NoProject;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Query the tenant-filtered RunHistory set (the ambient tenant filter applies automatically).
    /// 2. A foreign tenant's run and a missing run both come back false.
    /// </remarks>
    public async Task<bool> RunBelongsToActingTenantAsync(RunId runId) =>
        await _db.RunHistory.AnyAsync(rh => rh.RunId == runId.Value).ConfigureAwait(false);

    /// <summary>Maps one EF-mapped <see cref="ApprovalTaskRecord"/> to its Domain <see cref="ApprovalTask"/>.</summary>
    /// <param name="record">The record read back from the database.</param>
    private static ApprovalTask ToDomain(ApprovalTaskRecord record) => new(
        new ApprovalTaskId(record.ApprovalTaskId),
        new RunId(record.RunId),
        record.NodeId,
        AssigneeRule.Parse(record.AssigneeRule),
        ApprovalTaskStatusExtensions.ParseCode(record.Status),
        record.SlaDeadline,
        record.CreatedAt,
        record.ResolvedBy is { } resolvedBy ? new UserId(resolvedBy) : null,
        record.Decision is { } decision ? ApprovalDecisionExtensions.ParseCode(decision) : null,
        record.Comment,
        record.ResolvedAt);
}
