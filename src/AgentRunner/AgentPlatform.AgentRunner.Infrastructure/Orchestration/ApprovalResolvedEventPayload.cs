// File: ApprovalResolvedEventPayload.cs
// The DTF external-event payload shape this component's own orchestrator waits for (via
// context.WaitForExternalEvent<ApprovalResolvedEventPayload>) and its own
// DurableTaskWorkflowEventPublisher raises. Owned entirely by this component (both the raiser and
// the waiter are this chunk's own code) - unlike WorkflowRunInput, there is no cross-deployable
// wire contract to match here, since build-approvals-hitl's own IWorkflowEventPublisher port
// (Application/Interfaces/IWorkflowEventPublisher.cs) is what this component's
// DurableTaskWorkflowEventPublisher implements; that interface's own parameters (RunId, TaskId,
// Decision), not this record, are the actual cross-component contract.

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>The payload carried by the <c>"ApprovalResolved"</c> DTF external event.</summary>
/// <param name="ApprovalTaskId">The Approvals task that was resolved, for correlation/diagnostics.</param>
/// <param name="Decision">The resolved decision, as its <c>ApprovalDecision</c> enum name (e.g. <c>"Approved"</c>, <c>"Rejected"</c>).</param>
public sealed record ApprovalResolvedEventPayload(Guid ApprovalTaskId, string Decision);
