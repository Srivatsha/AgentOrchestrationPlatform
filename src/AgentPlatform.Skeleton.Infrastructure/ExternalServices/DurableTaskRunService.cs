// File: DurableTaskRunService.cs
// The concrete implementation of Application's IRunStarter and IRunStatusReader
// ports, backed by the Durable Task Framework's own TaskHubClient. This is the
// only class in the solution that translates between Application's run
// vocabulary (StartRunRequest/RunStatusResult) and DTF's orchestration-instance
// vocabulary (OrchestrationInstance/OrchestrationState) - both the Runner's
// composition root and the WebApi's composition root resolve this same
// implementation for the two ports.

using System;
using System.Threading;
using System.Threading.Tasks;
using AgentPlatform.Skeleton.Application.Dtos;
using AgentPlatform.Skeleton.Application.Exceptions;
using AgentPlatform.Skeleton.Application.Interfaces;
using AgentPlatform.Skeleton.Infrastructure.Orchestration;
using DurableTask.Core;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Skeleton.Infrastructure.ExternalServices;

/// <summary>Starts and reads the status of workflow runs via a Durable Task Framework <see cref="TaskHubClient"/>.</summary>
public sealed class DurableTaskRunService : IRunStarter, IRunStatusReader
{
    private readonly TaskHubClient _taskHubClient;
    private readonly ILogger<DurableTaskRunService> _logger;

    /// <summary>Creates the service over a configured <see cref="TaskHubClient"/>.</summary>
    /// <param name="taskHubClient">The DTF client used to create instances and query their state.</param>
    /// <param name="logger">Structured logger for run lifecycle events.</param>
    public DurableTaskRunService(TaskHubClient taskHubClient, ILogger<DurableTaskRunService> logger)
    {
        _taskHubClient = taskHubClient;
        _logger = logger;
    }

    /// <summary>
    /// Begins executing the given workflow's graph as a new run.
    /// </summary>
    /// <param name="request">Which workflow to run and its input payload.</param>
    /// <param name="cancellationToken">Signaled if the caller gives up waiting for the run to be accepted.</param>
    /// <returns>The new run's identifier, equal to the underlying DTF orchestration instance id.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Generate a fresh instance id - the walking skeleton does not enforce
    ///    idempotency keys yet (that is a full Web API Gateway concern per
    ///    component-technical-specification.md §3), so every call starts a new run.
    /// 2. Map the Application-level StartRunRequest into Infrastructure's
    ///    WorkflowRunInput, the shape the orchestrator actually receives.
    /// 3. Ask TaskHubClient to create the orchestration instance - this is what
    ///    persists the run's initial history row into the DTF SQL Server schema,
    ///    making it durable from this point forward.
    /// 4. Return the instance id as the run id; Application and every caller
    ///    above it only ever see this opaque string.
    /// </remarks>
    public async Task<StartRunResult> StartRunAsync(StartRunRequest request, CancellationToken cancellationToken)
    {
        var instanceId = Guid.NewGuid().ToString("N");
        var orchestrationInput = new WorkflowRunInput(request.WorkflowId, request.InputPayloadJson);

        _logger.LogInformation("Starting run {RunId} for workflow {WorkflowId}.", instanceId, request.WorkflowId);
        var instance = await _taskHubClient
            .CreateOrchestrationInstanceAsync(typeof(WorkflowOrchestration), instanceId, orchestrationInput)
            .ConfigureAwait(false);

        return new StartRunResult(instance.InstanceId);
    }

    /// <summary>
    /// Fetches the current status of the given run.
    /// </summary>
    /// <param name="runId">The run identifier returned by <see cref="StartRunAsync"/>.</param>
    /// <param name="cancellationToken">Signaled if the caller gives up waiting.</param>
    /// <returns>The run's current <see cref="RunStatusResult"/>.</returns>
    /// <exception cref="RunNotFoundException">Thrown when no orchestration instance with <paramref name="runId"/> exists.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Query DTF's own state store for the instance - this is the "way to
    ///    observe the run reach Completed" the chunk's Deliverables call for; a
    ///    later chunk correlates this with a thin execution.RunHistory pointer
    ///    row, which does not exist yet in this Tier 0 slice.
    /// 2. Treat a null result as "no such run" rather than letting a caller
    ///    dereference a missing state.
    /// 3. Map DTF's OrchestrationStatus enum onto Application's coarser
    ///    RunExecutionStatus vocabulary.
    /// 4. Surface the recorded Output only once the run has actually completed -
    ///    it is meaningless (and typically null) before then.
    /// </remarks>
    public async Task<RunStatusResult> GetRunStatusAsync(string runId, CancellationToken cancellationToken)
    {
        var state = await _taskHubClient.GetOrchestrationStateAsync(runId).ConfigureAwait(false);
        if (state is null)
        {
            throw new RunNotFoundException(runId);
        }

        var status = MapStatus(state.OrchestrationStatus);
        var output = state.OrchestrationStatus == OrchestrationStatus.Completed ? state.Output : null;

        return new RunStatusResult(runId, status, CurrentNodeId: null, output, state.LastUpdatedTime);
    }

    /// <summary>Maps a DTF <see cref="OrchestrationStatus"/> onto the coarser Application-level <see cref="RunExecutionStatus"/>.</summary>
    /// <param name="dtfStatus">The status value read from DTF's orchestration state.</param>
    /// <returns>The corresponding <see cref="RunExecutionStatus"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Map Completed directly to Completed.
    /// 2. Map Failed, Terminated, and Canceled all to Failed - Application does
    ///    not yet distinguish these (that finer error-category taxonomy belongs
    ///    to the full Agent Runner/Executor build's NodeResult.ErrorCategory).
    /// 3. Map Pending to Pending.
    /// 4. Treat every remaining value (Running, ContinuedAsNew, Suspended) as
    ///    Running, since from a caller's perspective the run is still in flight.
    /// </remarks>
    private static RunExecutionStatus MapStatus(OrchestrationStatus dtfStatus) => dtfStatus switch
    {
        OrchestrationStatus.Completed => RunExecutionStatus.Completed,
        OrchestrationStatus.Failed => RunExecutionStatus.Failed,
        OrchestrationStatus.Terminated => RunExecutionStatus.Failed,
        OrchestrationStatus.Canceled => RunExecutionStatus.Failed,
        OrchestrationStatus.Pending => RunExecutionStatus.Pending,
        _ => RunExecutionStatus.Running
    };
}
