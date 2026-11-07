// File: DurableTaskApprovalEventPublisher.cs
// The real IWorkflowEventPublisher for the Approvals API process. AddApprovalsHitl registers the
// in-memory publisher by default, which nothing outside its own process can observe - so, as
// originally shipped, a person resolving a task in the deployed API never woke the paused run (a
// second defect found while reproducing the chunk's approval flow; the first was the missing
// authentication). This class raises the exact "ApprovalResolved" external event the Runner's
// WorkflowOrchestration waits on, through a TaskHubClient over the SAME task hub the Runner worker
// claims work from, so no new network path into the execution plane is needed (the same property the
// cancel event relies on).
//
// It deliberately duplicates the wire shape of AgentRunner.Infrastructure's own
// DurableTaskWorkflowEventPublisher instead of referencing it: Approvals must not take a dependency
// on the Runner's Infrastructure (project structure convention), and the payload
// {DecisionCode, ApprovalTaskId} plus the event name "ApprovalResolved" are the contract, pinned by
// the end-to-end approval test.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.ExternalServices;

using System.Text.Json;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

using DurableTask.Core;

using Microsoft.Extensions.Logging;

using Polly;
using Polly.Retry;

/// <summary>Raises the Runner's <c>ApprovalResolved</c> external event through the shared task hub.</summary>
public sealed class DurableTaskApprovalEventPublisher : IWorkflowEventPublisher
{
    /// <summary>The external event name the orchestration waits on (see WorkflowOrchestration.ApprovalResolvedEventName).</summary>
    public const string ApprovalResolvedEventName = "ApprovalResolved";

    private sealed record ApprovalResolvedPayload(string DecisionCode, Guid ApprovalTaskId);

    private readonly TaskHubClient _taskHubClient;
    private readonly ILogger<DurableTaskApprovalEventPublisher> _logger;
    private readonly ResiliencePipeline _retryPipeline;

    /// <summary>Creates the publisher over a task hub client.</summary>
    /// <param name="taskHubClient">Client for the shared task hub.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public DurableTaskApprovalEventPublisher(TaskHubClient taskHubClient, ILogger<DurableTaskApprovalEventPublisher> logger)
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
                    _logger.LogWarning(args.Outcome.Exception, "RaiseEventAsync attempt {Attempt} failed while publishing ApprovalResolved; retrying.", args.AttemptNumber + 1);
                    return ValueTask.CompletedTask;
                },
            })
            .AddTimeout(TimeSpan.FromSeconds(30))
            .Build();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Look up the run's orchestration instance (its instance id is the run id); if none exists
    ///    there is nothing to resume, which is logged and not an error.
    /// 2. Raise "ApprovalResolved" with the decision code and the resolved task id, under a bounded
    ///    retry and timeout so a transient task-hub blip does not fail an already-committed resolve.
    /// </remarks>
    public async Task PublishApprovalResolvedAsync(RunId runId, ApprovalTaskId taskId, ApprovalDecision decision, CancellationToken cancellationToken)
    {
        var instance = new OrchestrationInstance { InstanceId = runId.ToString() };
        var state = await _taskHubClient.GetOrchestrationStateAsync(instance.InstanceId).ConfigureAwait(false);
        if (state is null)
        {
            _logger.LogWarning("No orchestration instance found for run {RunId} (task {TaskId}); nothing to resume.", runId, taskId);
            return;
        }

        var payloadJson = JsonSerializer.Serialize(new ApprovalResolvedPayload(decision.ToCode(), taskId.Value));
        await _retryPipeline.ExecuteAsync(
            async _ => await _taskHubClient.RaiseEventAsync(instance, ApprovalResolvedEventName, payloadJson).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Raised ApprovalResolved for run {RunId} (task {TaskId}, decision {Decision}).", runId, taskId, decision);
    }
}
