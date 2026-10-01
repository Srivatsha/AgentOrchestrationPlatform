// File: DurableTaskWorkflowEventPublisher.cs
// The real DurableTaskClient-backed IWorkflowEventPublisher implementation
// AgentPlatform.ApprovalsHitl.Application.Interfaces.IWorkflowEventPublisher's own file header
// names as this chunk's job to add: "the real consumer of this event - a paused DTF orchestration
// blocked on WaitForExternalEvent inside build-agent-runner-executor... A real DurableTaskClient-
// backed implementation is build-agent-runner-executor's own job to add once it exists, against
// this exact interface." This class raises the exact "ApprovalResolved" external event
// WorkflowOrchestration.cs's own RunTask loop waits on (see that file's own remarks for the full,
// generic AwaitingExternalEvent mechanism), against the SAME task hub ("AgentPlatform") this
// component's Worker claims work from - a TaskHubClient constructed against that hub/database can
// raise an event for any instance id without any in-process reference to this component's own
// orchestrator/activity types, which is what lets ApprovalsHitl (a separate deployable) drive this
// event in production once it is wired to use this class instead of its own default
// InMemoryWorkflowEventPublisher (see HttpApprovalTaskServiceClient.cs's header for the disclosed
// gap in that wiring today).
namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using DurableTask.Core;
using Microsoft.Extensions.Logging;

/// <summary>Real, DTF-backed <see cref="IWorkflowEventPublisher"/> - raises the <c>"ApprovalResolved"</c> external event against a paused <c>WorkflowOrchestration</c> instance.</summary>
public sealed class DurableTaskWorkflowEventPublisher : IWorkflowEventPublisher
{
    private readonly TaskHubClient _taskHubClient;
    private readonly ILogger<DurableTaskWorkflowEventPublisher> _logger;

    /// <summary>Creates the publisher over the same <see cref="TaskHubClient"/>/task hub this component's Worker runs against.</summary>
    /// <param name="taskHubClient">The DTF client used to raise the external event.</param>
    /// <param name="logger">Structured logger for resolution events.</param>
    public DurableTaskWorkflowEventPublisher(TaskHubClient taskHubClient, ILogger<DurableTaskWorkflowEventPublisher> logger)
    {
        _taskHubClient = taskHubClient;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Look up the live OrchestrationInstance for runId.ToString() - the DTF instance id is the
    ///    RunId string verbatim, per the Gateway's own dispatch contract (WorkflowOrchestration.cs's
    ///    own header).
    /// 2. Raise "ApprovalResolved" on that instance, with the resolved decision's code
    ///    ("Approved"/"Rejected") as the event payload - WorkflowOrchestration's own
    ///    context.WaitForExternalEvent&lt;string&gt; call deserializes exactly this shape.
    /// 3. If no such instance exists (a stale/incorrect RunId), log and return rather than throw -
    ///    matching IWorkflowEventPublisher's own contract, which does not document a "run not
    ///    found" exception; the caller (ApprovalTaskService.ResolveAsync) has already durably
    ///    recorded the resolution regardless of whether the orchestration is still there to hear it.
    /// </remarks>
    public async Task PublishApprovalResolvedAsync(RunId runId, ApprovalTaskId taskId, ApprovalDecision decision, CancellationToken cancellationToken)
    {
        var instance = new OrchestrationInstance { InstanceId = runId.ToString() };

        var state = await _taskHubClient.GetOrchestrationStateAsync(instance.InstanceId).ConfigureAwait(false);
        if (state is null)
        {
            _logger.LogWarning("PublishApprovalResolvedAsync: no orchestration instance found for run {RunId} (task {TaskId}); nothing to resume.", runId, taskId);
            return;
        }

        await _taskHubClient.RaiseEventAsync(instance, "ApprovalResolved", decision.ToCode()).ConfigureAwait(false);

        _logger.LogInformation("Raised ApprovalResolved for run {RunId} (task {TaskId}, decision {Decision}).", runId, taskId, decision);
    }
}
