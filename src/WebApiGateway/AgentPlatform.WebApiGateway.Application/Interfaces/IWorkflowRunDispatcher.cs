// File: IWorkflowRunDispatcher.cs
// The DIP seam over the Durable Task Framework client, per this chunk's own SKILL.md chat
// decision ("StartRunAsync calls the Durable Task Framework client directly to schedule a new
// orchestration instance") and component-technical-specification.md §3's SOLID section ("ISP -
// IWorkflowRunReader and IWorkflowRunDispatcher are separate interfaces"). Application depends on
// this abstraction only; the concrete DurableTask.Core TaskHubClient reference lives entirely in
// Infrastructure/ExternalServices/DurableTaskWorkflowRunDispatcher.cs, per the Project structure
// convention ("Infrastructure/ExternalServices - the one place a concrete SDK is referenced").
//
// CRITICAL INTEGRATION CONTRACT: this component schedules an orchestration instance by NAME and
// VERSION (DTF's TaskHubClient.CreateOrchestrationInstanceAsync(string name, string version, ...)
// overload), never by a concrete orchestrator Type - the real orchestrator implementation
// (component-technical-specification.md §7's IWorkflowOrchestrator) belongs to
// build-agent-runner-executor, a separate, not-yet-built component (Tier 2.5). This is the
// integration contract this chunk hands forward: whatever build-agent-runner-executor registers
// its TaskOrchestration under (via DTF's ObjectCreator<TaskOrchestration> mechanism, the same
// pattern build-walking-skeleton's own AddSkeletonWorkerHost already demonstrates) MUST use the
// exact name/version constants this file declares, or a run this Gateway schedules will sit in
// DTF's queue forever with no worker able to claim it. Documented here, in
// Infrastructure/ExternalServices/DurableTaskWorkflowRunDispatcher.cs, and in this chunk's own
// completion report - not a silent assumption.

using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Schedules and queries the Durable Task Framework orchestration instance backing one run.</summary>
public interface IWorkflowRunDispatcher
{
    /// <summary>
    /// The orchestration name this component schedules instances under. A future Agent
    /// Runner/Executor's registered TaskOrchestration must match this name/version exactly for a
    /// scheduled instance to ever be claimed and executed.
    /// </summary>
    const string OrchestrationName = "AgentPlatform.WorkflowRun";

    /// <summary>The orchestration version this component schedules instances under. See <see cref="OrchestrationName"/>.</summary>
    const string OrchestrationVersion = "1.0";

    /// <summary>
    /// Schedules a new Durable Task Framework orchestration instance for the given run.
    /// </summary>
    /// <param name="runId">The run id to use, verbatim, as the DTF instance id.</param>
    /// <param name="workflowVersionId">The promoted version to execute - passed as part of the
    /// orchestration input so a future Runner fetches the graph fresh from the Registry rather
    /// than trusting a stale copy (component-technical-specification.md §3's StartRunAsync Step 4
    /// rationale, adapted from the message-bus wording to this chunk's direct-DTF-client design).</param>
    /// <param name="inputPayloadJson">The run's input payload.</param>
    /// <param name="cancellationToken">Propagates cancellation of the scheduling call.</param>
    Task DispatchAsync(RunId runId, WorkflowVersionId workflowVersionId, string inputPayloadJson, CancellationToken cancellationToken = default);

    /// <summary>
    /// Queries the live status of a previously dispatched run's orchestration instance.
    /// </summary>
    /// <param name="runId">The run to query, matching the DTF instance id it was dispatched under.</param>
    /// <param name="cancellationToken">Propagates cancellation of the query.</param>
    /// <returns>The observed <see cref="RunStatus"/>, and the run's output payload once terminal
    /// with a successful outcome (null otherwise), or null for the status if no such instance
    /// exists in DTF's store (a dispatch that has not yet been observed, or an id from another
    /// task hub).</returns>
    Task<(RunStatus? Status, string? OutputPayloadJson)> GetStatusAsync(RunId runId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Raises the "RunCancelRequested" event for a run's orchestration instance through the shared
    /// task hub. The Runner ends the run cooperatively; this never terminates it.
    /// </summary>
    /// <param name="runId">The run whose instance receives the event.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns><see langword="true"/> if the event was raised; <see langword="false"/> when no orchestration
    /// instance exists yet (a Queued run whose dispatch has not created it).</returns>
    Task<bool> TryRaiseCancelAsync(RunId runId, CancellationToken cancellationToken = default);
}
