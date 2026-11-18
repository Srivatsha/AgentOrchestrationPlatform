// File: IApprovalTaskService.cs
// The literal public contract from component-technical-specification.md §5's "Core contracts"
// block, reproduced signature-for-signature (including its exact XML doc text and Steps
// walkthrough) - this is the fixed interface build-web-api-gateway and, eventually,
// build-agent-runner-executor code against. Internally, ApprovalTaskService (Services/) composes
// this from the SRP-segregated IApprovalTaskStore/INotificationDispatcher/ISlaMonitor/
// IWorkflowEventPublisher/IApprovalAuthorizationService the spec's own SOLID section names -
// those are the real interfaces satisfying SRP/OCP/ISP/DIP; this one is the use-case-level facade
// a caller actually depends on.

namespace AgentPlatform.ApprovalsHitl.Application.Interfaces;

using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.Exceptions;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>Raises, tracks, and resolves a human approval gate inside a running workflow.</summary>
public interface IApprovalTaskService
{
    /// <remarks>
    /// Steps:
    /// 1. Persist an ApprovalTasks row: RunId, NodeId, AssigneeRule,
    ///    CreatedAt, SlaDeadline (computed from the node's configured SLA).
    /// 2. Resolve concrete assignees from AssigneeRule (a user, a role,
    ///    or a group) via the identity provider.
    /// 3. Fan the task out through every configured INotificationChannel
    ///    for the resolved assignees; channel failures are logged but
    ///    never block task creation - the task exists even if the ping doesn't land.
    /// 4. Return the created task's ID for correlation.
    /// </remarks>
    Task<ApprovalTaskId> CreateAsync(CreateApprovalTaskRequest request);

    /// <summary>
    /// Resolves a pending task, then signals the waiting orchestration.
    /// </summary>
    /// <exception cref="TaskAlreadyResolvedException">
    /// Thrown on a double-resolution race; callers should treat this as
    /// a benign "someone else already handled it," not a failure.
    /// </exception>
    /// <remarks>
    /// Steps:
    /// 1. Atomically transition the task from Pending to Resolved
    ///    (a conditional update - "WHERE Status = Pending" - is the
    ///    concurrency guard; a second concurrent resolve affects zero
    ///    rows and throws TaskAlreadyResolvedException).
    /// 2. Record who resolved it, when, decision, and optional comment.
    /// 3. Publish the resolution via IWorkflowEventPublisher, keyed by
    ///    the task's RunId, so the paused orchestration resumes.
    /// 4. Cancel any pending SLA-escalation notifications for this task.
    /// </remarks>
    Task ResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment);

    /// <summary>
    /// Closes every Pending task of a cancelled run as <c>Cancelled</c> (component spec section 22).
    /// Called by the Runner's cancellation cleanup with its tenant-scoped service token.
    /// </summary>
    /// <param name="runId">The cancelled run.</param>
    /// <returns>How many tasks were closed; zero when the run has none pending (idempotent).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Conditionally update every task of the run that is still Pending (and belongs to the
    ///    caller's tenant, via the RunHistory join) to Cancelled - the same conditional-update
    ///    guard ResolveAsync uses, so a task resolved a moment earlier is left alone.
    /// 2. Only Pending tasks are ever swept for SLA escalation, so a Cancelled task stops
    ///    producing SLA notifications by construction.
    /// 3. A later ResolveAsync on a Cancelled task finds it already closed and throws
    ///    TaskAlreadyResolvedException - the same 409 as a double-resolve.
    /// </remarks>
    Task<int> CancelForRunAsync(RunId runId);
}
