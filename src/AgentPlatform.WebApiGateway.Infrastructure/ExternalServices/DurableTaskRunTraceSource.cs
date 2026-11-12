// File: DurableTaskRunTraceSource.cs
// IRunTraceSource over the Durable Task Framework client. History in DTF is keyed by
// (instance id, execution id) and the Gateway only knows the instance id (the RunId), so the
// latest execution id is read from the instance state first - the same client the dispatcher
// already holds. Both reads are plain SELECTs against the task hub schema, safe to poll.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using DurableTask.Core;

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>Reads a run's Durable Task history and, for a crashed orchestration, its failure text.</summary>
public sealed class DurableTaskRunTraceSource : IRunTraceSource
{
    private readonly TaskHubClient _taskHubClient;

    /// <summary>Creates the source over the Gateway's shared <see cref="TaskHubClient"/>.</summary>
    public DurableTaskRunTraceSource(TaskHubClient taskHubClient)
    {
        _taskHubClient = taskHubClient;
    }

    /// <inheritdoc />
    public Task<RunTrace> GetTraceAsync(RunId runId, CancellationToken cancellationToken = default) =>
        GetInstanceTraceAsync(runId.ToString(), cancellationToken);

    /// <inheritdoc />
    public async Task<RunTrace> GetInstanceTraceAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        var state = await _taskHubClient.GetOrchestrationStateAsync(instanceId).ConfigureAwait(false);
        if (state?.OrchestrationInstance is null)
        {
            // Nothing in the engine yet (just dispatched, or no worker has touched it).
            return new RunTrace(null, null);
        }

        var history = await _taskHubClient.GetOrchestrationHistoryAsync(state.OrchestrationInstance).ConfigureAwait(false);
        var failure = state.OrchestrationStatus == OrchestrationStatus.Failed ? state.Output : null;
        var finished = state.OrchestrationStatus is OrchestrationStatus.Completed or OrchestrationStatus.Failed or OrchestrationStatus.Terminated or OrchestrationStatus.Canceled;
        return new RunTrace(
            history,
            failure,
            DateTime.SpecifyKind(state.CreatedTime, DateTimeKind.Utc),
            finished ? DateTime.SpecifyKind(state.CompletedTime, DateTimeKind.Utc) : null);
    }
}
