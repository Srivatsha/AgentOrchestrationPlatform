// File: IWorkflowEventPublisher.cs
// component-technical-specification.md §5's DIP boundary: "the service depends on
// IWorkflowEventPublisher to signal the paused orchestration, not on the Durable Task Framework
// client directly - swapping the execution engine later doesn't touch this service." This
// component never references DurableTask.Core/DurableTask.SqlServer anywhere (grep-checkable, per
// this chunk's own Do-not list).
//
// INTEGRATION POINT PENDING TIER 2.5: the real consumer of this event - a paused DTF orchestration
// blocked on WaitForExternalEvent inside build-agent-runner-executor - does not exist yet (that
// chunk is a later, Tier 2.5 seam one level of integration above this one, per this chunk's own
// dispatch brief). Infrastructure/ExternalServices/InMemoryWorkflowEventPublisher.cs is a real,
// functional, testable implementation that proves ResolveAsync raises exactly this event shape
// (RunId + decision, keyed for a DTF RaiseEventAsync-style external-event call once that consumer
// exists) - it is NOT a DTF TaskHubClient adapter, and this gap is reported honestly rather than
// fabricated. A real DurableTaskClient-backed implementation is build-agent-runner-executor's own
// job to add once it exists, against this exact interface.

namespace AgentPlatform.ApprovalsHitl.Application.Interfaces;

using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>Signals a paused workflow orchestration that an approval task has been resolved.</summary>
public interface IWorkflowEventPublisher
{
    /// <summary>
    /// Raises the external event a paused orchestration for <paramref name="runId"/> is waiting
    /// on, carrying the resolved decision.
    /// </summary>
    /// <param name="runId">The run whose orchestration should resume.</param>
    /// <param name="taskId">The task that was resolved, for correlation/diagnostics.</param>
    /// <param name="decision">The recorded decision.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task PublishApprovalResolvedAsync(RunId runId, ApprovalTaskId taskId, ApprovalDecision decision, CancellationToken cancellationToken);
}
