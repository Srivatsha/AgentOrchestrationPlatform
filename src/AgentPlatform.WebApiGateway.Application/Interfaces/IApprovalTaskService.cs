// File: IApprovalTaskService.cs
// THIS IS A MIRROR, NOT A REIMPLEMENTATION - read this header before touching this file.
//
// This chunk's own SKILL.md lists build-approvals-hitl among its interface-level dependencies
// ("Depends on: interfaces from build-workflow-registry, build-approvals-hitl"), and
// component-technical-specification.md §1's Console contract (IApprovalClient.resolve) requires
// this Gateway to expose an HTTP endpoint the Console's approval-resolution UI calls. But
// build-approvals-hitl is a concurrent Tier 2 sibling (master-build-orchestrator/SKILL.md: "code
// against the interface signatures already fixed in the spec... do not block"), and at the time
// this chunk was built, no AgentPlatform.ApprovalsHitl.Application project exists on disk yet for
// this project to take a real ProjectReference on.
//
// The member below is copied CHARACTER-FOR-CHARACTER from component-technical-specification.md
// §5's Core contracts block for ResolveAsync - not redesigned, not renamed. CreateAsync is
// deliberately NOT mirrored here: this chunk's own Deliverables never call for task creation (only
// Console's resolve action, per §1), so mirroring it would be scope creep with nothing in this
// component to exercise it.
//
// THIS FILE MUST BE SUPERSEDED, NOT KEPT, once build-approvals-hitl lands: the moment
// AgentPlatform.ApprovalsHitl.Application.Interfaces.IApprovalTaskService exists as a real,
// Approved project, Api/DependencyInjection should take a real ProjectReference to it (the same
// pattern already proven for AgentPlatform.WorkflowRegistry.Application's IWorkflowVersionReader/
// IPromotionService - see Infrastructure/Persistence/EfPromotedWorkflowVersionResolver.cs), delete
// this mirror and its Domain-layer mirror types (ApprovalTaskId, UserId, ApprovalDecision,
// TaskAlreadyResolvedException), and Infrastructure/ExternalServices/
// UnavailableApprovalTaskService.cs's honest "not yet integrated" placeholder implementation
// (documented in that file's own header) should be replaced with a real one. Flagged to the
// Architect as a deliberate, temporary seam - not a finished integration - per this chunk's own
// dispatch brief instruction to code against the interface signature, not the implementation.

using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>
/// MIRROR of build-approvals-hitl's own <c>IApprovalTaskService</c> (component-technical-
/// specification.md §5) - see this file's header for why a mirror exists and how it is expected
/// to be superseded. Raises, tracks, and resolves a human approval gate inside a running workflow.
/// </summary>
public interface IApprovalTaskService
{
    /// <summary>
    /// Resolves a pending task, then signals the waiting orchestration.
    /// </summary>
    /// <exception cref="Domain.Exceptions.TaskAlreadyResolvedException">
    /// Thrown on a double-resolution race; callers should treat this as
    /// a benign "someone else already handled it," not a failure.
    /// </exception>
    /// <remarks>
    /// Steps (owned by build-approvals-hitl's real implementation once it lands):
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
}
