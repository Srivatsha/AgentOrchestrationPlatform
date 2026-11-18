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
//
// REVISION CYCLE 1 (Gamora, non-blocking, both applied here):
// 1. RETRY: this method used to do a single fire-and-forget RaiseEventAsync with no retry.
//    RaiseEventAsync is a real outbound call (a SQL write against the DTF-SqlServer-backed task
//    hub) and this component's own reliability convention (every outbound call wrapped in
//    timeout/retry/circuit-breaking - see PollyCircuitBreakerGate.cs for this solution's own
//    precedent) was not applied to it. A transient SQL blip here, with no retry, would surface as
//    an unhandled exception out of ApprovalTaskService.ResolveAsync (see that class's own
//    ResolveAsync, which this chunk may not edit - AgentPlatform.ApprovalsHitl.* is an
//    already-Approved chunk) EVEN THOUGH TryResolveAsync had already durably committed the
//    resolution a moment earlier - i.e. the human's decision is saved, but the run never resumes
//    and the caller is told the call failed. A bounded Polly retry (exponential backoff, a few
//    attempts, comfortably under the HTTP client's own timeout budgets) absorbs a transient SQL/
//    task-hub blip without the caller ever seeing it.
//    RESIDUAL RISK THIS CHUNK CANNOT CLOSE: there is still no outbox/reconciliation job on
//    ApprovalsHitl's own side (out of this chunk's boundary - see this file's own Do-not-edit
//    constraint above). If every retry attempt here is exhausted (a sustained, not transient,
//    outage), this method still throws, ResolveAsync still surfaces that failure to its caller, and
//    - because TryResolveAsync already durably committed "Resolved" before this call ever ran -
//    the task now permanently reads Resolved with no event ever delivered and no automatic retry
//    after this request returns. Closing that gap for real needs an outbox row ApprovalsHitl writes
//    in the SAME transaction as TryResolveAsync, with a background reconciliation job that retries
//    undelivered rows - a change to AgentPlatform.ApprovalsHitl.Application's own persistence shape,
//    flagged here (and in that chunk's own "Known production defects" notes) for a future revision
//    of that already-Approved chunk, not something this chunk may implement by editing its files.
// 2. PAYLOAD: now carries the resolved ApprovalTaskId alongside the decision code, not just the
//    bare code - see HumanApprovalNodeExecutor.cs's own header for why (that executor's own
//    disclosed non-idempotency on replay means more than one approval task can exist for the same
//    node; carrying the task id lets a future revision correlate the event to the specific task
//    that was actually resolved instead of assuming there is only ever one).
namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using System.Text.Json;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using DurableTask.Core;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;

/// <summary>Real, DTF-backed <see cref="IWorkflowEventPublisher"/> - raises the <c>"ApprovalResolved"</c> external event against a paused <c>WorkflowOrchestration</c> instance.</summary>
public sealed class DurableTaskWorkflowEventPublisher : IWorkflowEventPublisher
{
    /// <summary>The event payload shape raised for "ApprovalResolved" - see this file's own header, item 2.</summary>
    /// <param name="DecisionCode">"Approved" or "Rejected" - see <see cref="ApprovalDecisionExtensions.ToCode"/>.</param>
    /// <param name="ApprovalTaskId">The resolved task's id, for correlation (see this file's own header, item 2).</param>
    private sealed record ApprovalResolvedPayload(string DecisionCode, Guid ApprovalTaskId);

    private readonly TaskHubClient _taskHubClient;
    private readonly ILogger<DurableTaskWorkflowEventPublisher> _logger;
    private readonly ResiliencePipeline _retryPipeline;

    /// <summary>Creates the publisher over the same <see cref="TaskHubClient"/>/task hub this component's Worker runs against.</summary>
    /// <param name="taskHubClient">The DTF client used to raise the external event.</param>
    /// <param name="logger">Structured logger for resolution events.</param>
    public DurableTaskWorkflowEventPublisher(TaskHubClient taskHubClient, ILogger<DurableTaskWorkflowEventPublisher> logger)
    {
        _taskHubClient = taskHubClient;
        _logger = logger;
        _retryPipeline = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = new PredicateBuilder().Handle<Exception>(ex => ex is not OperationCanceledException),
                MaxRetryAttempts = 4,
                BackoffType = DelayBackoffType.Exponential,
                Delay = TimeSpan.FromMilliseconds(250),
                OnRetry = args =>
                {
                    _logger.LogWarning(
                        args.Outcome.Exception,
                        "RaiseEventAsync attempt {AttemptNumber} failed while publishing ApprovalResolved; retrying.",
                        args.AttemptNumber + 1);
                    return ValueTask.CompletedTask;
                }
            })
            .Build();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Look up the live OrchestrationInstance for runId.ToString() - the DTF instance id is the
    ///    RunId string verbatim, per the Gateway's own dispatch contract (WorkflowOrchestration.cs's
    ///    own header).
    /// 2. If no such instance exists (a stale/incorrect RunId), log and return rather than throw -
    ///    matching IWorkflowEventPublisher's own contract, which does not document a "run not
    ///    found" exception; the caller (ApprovalTaskService.ResolveAsync) has already durably
    ///    recorded the resolution regardless of whether the orchestration is still there to hear it.
    /// 3. Raise "ApprovalResolved" on that instance, through a bounded Polly retry pipeline (see
    ///    this file's own header, item 1), with a JSON payload carrying both the resolved decision
    ///    code and the task id (item 2) - HumanApprovalNodeExecutor.NormalizeDecisionCode on the
    ///    receiving side accepts this shape (and, defensively, the legacy bare/quoted-string shape).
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

        var payloadJson = JsonSerializer.Serialize(new ApprovalResolvedPayload(decision.ToCode(), taskId.Value));

        await _retryPipeline.ExecuteAsync(
            async ct => await _taskHubClient.RaiseEventAsync(instance, "ApprovalResolved", payloadJson).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Raised ApprovalResolved for run {RunId} (task {TaskId}, decision {Decision}).", runId, taskId, decision);
    }
}
