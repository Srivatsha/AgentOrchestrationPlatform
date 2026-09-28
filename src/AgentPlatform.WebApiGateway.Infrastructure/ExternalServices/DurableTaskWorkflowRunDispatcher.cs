// File: DurableTaskWorkflowRunDispatcher.cs
// The concrete IWorkflowRunDispatcher - the ONE class in this component referencing
// DurableTask.Core directly, per the Project structure convention ("Infrastructure/
// ExternalServices - the one place a concrete SDK is referenced") and this chunk's own chat
// decision on record: no message bus, this Gateway's StartRunAsync calls the Durable Task
// Framework client directly to schedule a new orchestration instance.
//
// Schedules by NAME/VERSION (IWorkflowRunDispatcher.OrchestrationName/OrchestrationVersion), not
// by a concrete orchestrator Type - see that interface's own file header for the full
// integration-contract rationale. Until build-agent-runner-executor exists and registers a
// TaskOrchestration under this exact name/version, a dispatched instance will sit in DTF's own
// queue in Pending status forever, with no worker able to claim it - this is expected, verified
// directly (see this chunk's completion report), and is not a defect in this component.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using DurableTask.Core;

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>The real <see cref="IWorkflowRunDispatcher"/> implementation over a Durable Task Framework <see cref="TaskHubClient"/>.</summary>
public sealed class DurableTaskWorkflowRunDispatcher : IWorkflowRunDispatcher
{
    /// <summary>The Durable Task Framework client used to schedule and query orchestration instances.</summary>
    private readonly TaskHubClient _taskHubClient;

    /// <summary>Creates the dispatcher over a configured <see cref="TaskHubClient"/>.</summary>
    /// <param name="taskHubClient">The DTF client used to create instances and query their state - shares the same task hub/database Tier 0's walking skeleton and future Runner components use.</param>
    public DurableTaskWorkflowRunDispatcher(TaskHubClient taskHubClient)
    {
        _taskHubClient = taskHubClient;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Build the WorkflowRunOrchestrationInput this run's future Runner will deserialize.
    /// 2. Call TaskHubClient.CreateOrchestrationInstanceAsync(name, version, instanceId, input) -
    ///    the by-NAME overload, using RunId's string form as the instance id (RunId.cs's file
    ///    header explains why the two are the same value by design). This is what persists the
    ///    run's initial history row into DTF's own SQL Server schema, making it durable and
    ///    async from this point forward, surviving a Runner being temporarily down - the exact
    ///    property this chunk's chat decision cites as the reason no message bus is needed yet.
    /// </remarks>
    public async Task DispatchAsync(RunId runId, WorkflowVersionId workflowVersionId, string inputPayloadJson, CancellationToken cancellationToken = default)
    {
        var input = new WorkflowRunOrchestrationInput(workflowVersionId.Value, inputPayloadJson);

        await _taskHubClient.CreateOrchestrationInstanceAsync(
            IWorkflowRunDispatcher.OrchestrationName,
            IWorkflowRunDispatcher.OrchestrationVersion,
            runId.ToString(),
            input).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Query DTF's own state store for the instance.
    /// 2. Return (null, null) if no such instance exists yet in DTF's store - the caller
    ///    (IWorkflowRunReader) falls back to the persisted execution.RunHistory row alone in that case.
    /// 3. Map DTF's OrchestrationStatus enum onto this component's own, coarser RunStatus.
    /// 4. Surface the recorded Output only once the run has actually completed successfully -
    ///    matching build-walking-skeleton's own DurableTaskRunService precedent for the identical mapping.
    /// </remarks>
    public async Task<(RunStatus? Status, string? OutputPayloadJson)> GetStatusAsync(RunId runId, CancellationToken cancellationToken = default)
    {
        var state = await _taskHubClient.GetOrchestrationStateAsync(runId.ToString()).ConfigureAwait(false);
        if (state is null)
        {
            return (null, null);
        }

        var status = MapStatus(state.OrchestrationStatus);
        var output = state.OrchestrationStatus == OrchestrationStatus.Completed ? state.Output : null;

        return (status, output);
    }

    /// <summary>Maps a DTF <see cref="OrchestrationStatus"/> onto this component's own <see cref="RunStatus"/>.</summary>
    /// <param name="dtfStatus">The status value read from DTF's orchestration state.</param>
    /// <returns>The corresponding <see cref="RunStatus"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Map Completed directly to Completed.
    /// 2. Map Failed and Terminated to Failed; Canceled to Cancelled - matching each DTF term to
    ///    the closest of this component's own eight ref.RunStatusCodes values.
    /// 3. Map Pending to Queued (DTF's own "accepted, not yet started" state).
    /// 4. Treat every remaining value (Running, ContinuedAsNew, Suspended) as Running, since from
    ///    a caller's perspective the run is still in flight.
    /// </remarks>
    private static RunStatus MapStatus(OrchestrationStatus dtfStatus) => dtfStatus switch
    {
        OrchestrationStatus.Completed => RunStatus.Completed,
        OrchestrationStatus.Failed => RunStatus.Failed,
        OrchestrationStatus.Terminated => RunStatus.Failed,
        OrchestrationStatus.Canceled => RunStatus.Cancelled,
        OrchestrationStatus.Pending => RunStatus.Queued,
        _ => RunStatus.Running
    };
}
