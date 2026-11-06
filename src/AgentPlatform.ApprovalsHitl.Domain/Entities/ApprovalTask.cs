// File: ApprovalTask.cs
// Domain aggregate root for hitl.ApprovalTasks - the real, atomic transition this row makes
// (Pending -> Resolved) is authoritatively enforced at the database level by
// EfApprovalTaskStore.TryResolveAsync's conditional UPDATE (never by loading and mutating this
// object, which would reintroduce the read-then-write race component-technical-specification.md
// §5 explicitly forbids). This entity instead exists so the STATE-TRANSITION RULE ITSELF (once
// resolved, always resolved; SLA breach is a function of wall-clock time, not a stored flag) has
// one place it is expressed and unit-testable in isolation from EF Core - Resolve() here is used
// by read/query mapping and by tests, never as the mechanism ResolveAsync's atomicity depends on.

namespace AgentPlatform.ApprovalsHitl.Domain.Entities;

using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.Exceptions;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>
/// A human approval gate raised by a paused workflow run.
/// </summary>
public sealed class ApprovalTask
{
    /// <summary>This task's identity.</summary>
    public ApprovalTaskId ApprovalTaskId { get; }

    /// <summary>The run this task pauses, via <c>execution.RunHistory</c>.</summary>
    public RunId RunId { get; }

    /// <summary>The workflow graph node that raised this task.</summary>
    public string NodeId { get; }

    /// <summary>Who is allowed to resolve this task.</summary>
    public AssigneeRule AssigneeRule { get; }

    /// <summary>The current lifecycle state.</summary>
    public ApprovalTaskStatus Status { get; private set; }

    /// <summary>The deadline by which a decision is expected before the SLA monitor escalates.</summary>
    public DateTimeOffset SlaDeadline { get; }

    /// <summary>When this task was created.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Who resolved this task, once resolved.</summary>
    public UserId? ResolvedBy { get; private set; }

    /// <summary>The decision recorded, once resolved.</summary>
    public ApprovalDecision? Decision { get; private set; }

    /// <summary>An optional free-text comment recorded at resolution.</summary>
    public string? Comment { get; private set; }

    /// <summary>When this task was resolved, once resolved.</summary>
    public DateTimeOffset? ResolvedAt { get; private set; }

    /// <summary>
    /// Reconstructs an <see cref="ApprovalTask"/> from already-persisted state (used when mapping
    /// a row read back from <c>hitl.ApprovalTasks</c>), or constructs a brand-new Pending task
    /// (used by <see cref="Application.Services.ApprovalTaskService.CreateAsync"/>).
    /// </summary>
    /// <param name="approvalTaskId">This task's identity.</param>
    /// <param name="runId">The run this task belongs to.</param>
    /// <param name="nodeId">The raising node's id; must not be null/blank.</param>
    /// <param name="assigneeRule">Who may resolve this task.</param>
    /// <param name="status">The current lifecycle state.</param>
    /// <param name="slaDeadline">The SLA deadline.</param>
    /// <param name="createdAt">Creation timestamp.</param>
    /// <param name="resolvedBy">Who resolved it, if resolved.</param>
    /// <param name="decision">The decision, if resolved.</param>
    /// <param name="comment">An optional comment, if resolved.</param>
    /// <param name="resolvedAt">When it was resolved, if resolved.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="nodeId"/> is null/blank.</exception>
    public ApprovalTask(
        ApprovalTaskId approvalTaskId,
        RunId runId,
        string nodeId,
        AssigneeRule assigneeRule,
        ApprovalTaskStatus status,
        DateTimeOffset slaDeadline,
        DateTimeOffset createdAt,
        UserId? resolvedBy = null,
        ApprovalDecision? decision = null,
        string? comment = null,
        DateTimeOffset? resolvedAt = null)
    {
        if (string.IsNullOrWhiteSpace(nodeId))
        {
            throw new ArgumentException("An approval task must name the node that raised it.", nameof(nodeId));
        }

        ApprovalTaskId = approvalTaskId;
        RunId = runId;
        NodeId = nodeId;
        AssigneeRule = assigneeRule;
        Status = status;
        SlaDeadline = slaDeadline;
        CreatedAt = createdAt;
        ResolvedBy = resolvedBy;
        Decision = decision;
        Comment = comment;
        ResolvedAt = resolvedAt;
    }

    /// <summary>
    /// Creates a brand-new Pending task with its SLA deadline computed from the given window.
    /// </summary>
    /// <param name="runId">The run raising this task.</param>
    /// <param name="nodeId">The raising node's id.</param>
    /// <param name="assigneeRule">Who may resolve this task.</param>
    /// <param name="slaWindow">How long from <paramref name="now"/> the resolver has before breach.</param>
    /// <param name="now">The current time (injected, never <see cref="DateTimeOffset.UtcNow"/> directly, for deterministic tests).</param>
    /// <returns>A new, Pending <see cref="ApprovalTask"/> with a freshly generated identity.</returns>
    public static ApprovalTask Create(RunId runId, string nodeId, AssigneeRule assigneeRule, TimeSpan slaWindow, DateTimeOffset now) =>
        new(ApprovalTaskId.New(), runId, nodeId, assigneeRule, ApprovalTaskStatus.Pending, now + slaWindow, now);

    /// <summary>
    /// Applies a resolution to this in-memory representation. Used for read-side projections and
    /// tests - never the mechanism that enforces the double-resolve guard, which is
    /// <c>EfApprovalTaskStore.TryResolveAsync</c>'s atomic conditional UPDATE.
    /// </summary>
    /// <param name="decision">The decision to record.</param>
    /// <param name="resolver">Who resolved it.</param>
    /// <param name="comment">An optional comment.</param>
    /// <param name="resolvedAt">When it was resolved.</param>
    /// <exception cref="TaskAlreadyResolvedException">Thrown when this task's <see cref="Status"/>
    /// is not <see cref="ApprovalTaskStatus.Pending"/>.</exception>
    public void Resolve(ApprovalDecision decision, UserId resolver, string? comment, DateTimeOffset resolvedAt)
    {
        if (Status != ApprovalTaskStatus.Pending)
        {
            throw new TaskAlreadyResolvedException(ApprovalTaskId);
        }

        Status = ApprovalTaskStatus.Resolved;
        Decision = decision;
        ResolvedBy = resolver;
        Comment = comment;
        ResolvedAt = resolvedAt;
    }

    /// <summary>Whether this task is still Pending and its SLA deadline has passed as of <paramref name="asOf"/>.</summary>
    /// <param name="asOf">The instant to evaluate against (injected, for deterministic SLA-monitor tests).</param>
    /// <summary>Closes a still-Pending task because its run was cancelled (section 22).</summary>
    /// <param name="cancelledAt">When the run's cancellation closed it.</param>
    /// <exception cref="TaskAlreadyResolvedException">The task was already closed.</exception>
    public void Cancel(DateTimeOffset cancelledAt)
    {
        if (Status != ApprovalTaskStatus.Pending)
        {
            throw new TaskAlreadyResolvedException(ApprovalTaskId);
        }

        Status = ApprovalTaskStatus.Cancelled;
        ResolvedAt = cancelledAt;
    }

    public bool IsSlaBreached(DateTimeOffset asOf) => Status == ApprovalTaskStatus.Pending && asOf >= SlaDeadline;
}
