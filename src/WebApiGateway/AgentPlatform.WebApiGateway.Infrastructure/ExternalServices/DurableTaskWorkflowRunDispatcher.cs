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

using System.Diagnostics;
using System.Text.Json;
using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using DurableTask.Core;

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>The real <see cref="IWorkflowRunDispatcher"/> implementation over a Durable Task Framework <see cref="TaskHubClient"/>.</summary>
public sealed class DurableTaskWorkflowRunDispatcher : IWorkflowRunDispatcher, IEngineRunObserver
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
        // Telemetry (build-opentelemetry): a short producer span marks the hand-off, and its W3C context (or, with no
        // listener, the ambient request span's) rides in the orchestration input so the Runner's spans join this
        // trace: one run is one trace. This is the Platform API side; the Runner restores it inside activities.
        // A trigger-started run already has its own run.start root (with a link to the fire); do not nest a second one.
        using var startSpan = Activity.Current?.OperationName == TelemetryNames.RunStartActivity
            ? null
            : PlatformTelemetry.Source.StartActivity(TelemetryNames.RunStartActivity, ActivityKind.Producer);
        startSpan?.SetTag(TelemetryAttributeNames.PlatformRunId, runId.ToString());
        startSpan?.SetTag(TelemetryAttributeNames.PlatformWorkflowVersionId, workflowVersionId.Value.ToString());
        // Only the traceparent is stored: an inbound tracestate is caller-controlled free text and is never kept in the durable input (T4).
        TraceContextCarrier.Capture(out var traceParent, out _);

        var input = new WorkflowRunOrchestrationInput(workflowVersionId.Value, inputPayloadJson, CancellationAware: true, RunStatusAware: true, TraceParent: traceParent, TraceState: null, FailureStopsRun: true, FailureEdgeExclusive: true, RecordsRunHost: true);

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
        var observation = await ObserveAsync(runId, cancellationToken).ConfigureAwait(false);
        return observation is null ? (null, null) : (observation.Status, observation.OutputPayloadJson);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The same read and mapping as <see cref="GetStatusAsync"/>, plus the engine's own timestamps, which the
    /// run-status repair needs so a repaired row gets the time the run really finished rather than the time of the repair.
    /// </remarks>
    public async Task<EngineRunObservation?> ObserveAsync(RunId runId, CancellationToken cancellationToken = default)
    {
        var state = await _taskHubClient.GetOrchestrationStateAsync(runId.ToString()).ConfigureAwait(false);
        if (state is null)
        {
            return null;
        }

        var output = state.OrchestrationStatus == OrchestrationStatus.Completed ? state.Output : null;

        // Paused and Retrying are only visible in the instance's history, so it is read only while
        // the engine says Running (a bounded, indexed read; a finished or pending run needs none).
        var awaitingApproval = false;
        var inRetryBackoff = false;
        if (state.OrchestrationStatus is not (OrchestrationStatus.Completed or OrchestrationStatus.Failed or OrchestrationStatus.Terminated
            or OrchestrationStatus.Canceled or OrchestrationStatus.Pending) && state.OrchestrationInstance is not null)
        {
            var history = await _taskHubClient.GetOrchestrationHistoryAsync(state.OrchestrationInstance).ConfigureAwait(false);
            var parsed = RunHistoryParser.Parse(history);
            awaitingApproval = parsed.AwaitingApproval;
            inRetryBackoff = parsed.InRetryBackoff;
        }

        var finished = state.OrchestrationStatus is OrchestrationStatus.Completed or OrchestrationStatus.Failed or OrchestrationStatus.Terminated or OrchestrationStatus.Canceled;
        return new EngineRunObservation(
            MapStatus(state.OrchestrationStatus, output, awaitingApproval, inRetryBackoff),
            output,
            AsUtc(state.CreatedTime),
            finished ? AsUtc(state.CompletedTime) : null);
    }

    /// <summary>Normalizes an engine timestamp: a default or sentinel value means "not set".</summary>
    private static DateTime? AsUtc(DateTime value) =>
        value == default || value.Year < 2000 || value.Year > 9000 ? null : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    /// <summary>The external event the Runner's orchestration listens for (WorkflowOrchestration.RunCancelRequestedEventName).</summary>
    public const string RunCancelRequestedEventName = "RunCancelRequested";

    /// <summary>
    /// Maps the engine's own state to a platform run status. This is the honest definition of the
    /// three statuses nothing used to produce (section 22, C1); the atlas's "event bus" is the
    /// Durable Task hub here.
    ///   Queued     - the run row exists but no orchestration instance does (not returned here: the
    ///                absence of an instance reads as null and leaves the stored status alone).
    ///   Dispatched - the instance is in the task hub and no worker has started it (engine Pending).
    ///   Running    - a worker has started it.
    ///   Paused     - Running, and suspended on an approval task (history shows the wait is open).
    ///   Retrying   - Running, and sitting in a retry backoff after a failed attempt.
    ///   Cancelled  - the engine reports Completed but the run's own output says it was ended by a
    ///                cancellation (or by an approval rejection, C3); a cooperative end is an engine
    ///                "Completed", so the output is the only place the difference lives.
    ///   Failed     - likewise a normal engine "Completed" whose output names a failed step
    ///                (FailedNodeId, build-run-failure-status): the run stopped on an unhandled step failure.
    ///                Cancelled wins over Failed when both are present.
    /// </summary>
    private static RunStatus MapStatus(OrchestrationStatus dtfStatus, string? output, bool awaitingApproval, bool inRetryBackoff) => dtfStatus switch
    {
        OrchestrationStatus.Completed => IsCancelledOutput(output) ? RunStatus.Cancelled : RunFailureReader.IsFailedOutput(output) ? RunStatus.Failed : RunStatus.Completed,
        OrchestrationStatus.Failed => RunStatus.Failed,
        OrchestrationStatus.Terminated => RunStatus.Failed,
        OrchestrationStatus.Canceled => RunStatus.Cancelled,
        OrchestrationStatus.Pending => RunStatus.Dispatched,
        _ => awaitingApproval ? RunStatus.Paused : inRetryBackoff ? RunStatus.Retrying : RunStatus.Running
    };

    /// <summary>True when a run's recorded output says it ended cancelled (WorkflowRunOutput.Cancelled).</summary>
    private static bool IsCancelledOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(output);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("Cancelled", out var c) && c.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryRaiseCancelAsync(RunId runId, CancellationToken cancellationToken = default)
    {
        var state = await _taskHubClient.GetOrchestrationStateAsync(runId.ToString()).ConfigureAwait(false);
        if (state?.OrchestrationInstance is null)
        {
            return false;
        }

        if (state.OrchestrationStatus is OrchestrationStatus.Completed or OrchestrationStatus.Failed or OrchestrationStatus.Terminated or OrchestrationStatus.Canceled)
        {
            // Already over: nothing to signal (the caller's status read raced the engine finishing).
            return true;
        }

        await _taskHubClient.RaiseEventAsync(state.OrchestrationInstance, RunCancelRequestedEventName, "cancel").ConfigureAwait(false);
        return true;
    }
}
