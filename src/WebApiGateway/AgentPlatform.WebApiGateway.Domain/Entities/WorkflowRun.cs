// File: WorkflowRun.cs
// The domain representation of one execution.RunHistory row - "Owned by: Web API / Run dispatch"
// per component-technical-specification.md §14. Deliberately a thin pointer, per that table's own
// comment ("Full history lives in DTF's own instance store"): this entity carries only what this
// component itself needs to answer StartRunAsync/GetRunAsync, never a duplicate of DTF's replay
// history. Behavior is limited to the state transitions this component itself is responsible for
// (recording dispatch, reconciling a live DTF status read back onto the thin pointer row) - it
// does not model the full run-state machine graph interpretation owns (component-technical-
// specification.md §7), since this component never interprets a graph.

using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Domain.Entities;

/// <summary>
/// A thin, durable pointer row correlating this component's own run identity with a Durable Task
/// Framework orchestration instance, the tenant that owns it, and the promoted workflow version
/// it executes.
/// </summary>
public sealed class WorkflowRun
{
    /// <summary>This run's identifier, also used verbatim as the DTF orchestration instance id.</summary>
    public RunId RunId { get; }

    /// <summary>The tenant this run belongs to. Set once at creation; never reassigned.</summary>
    public TenantId TenantId { get; }

    /// <summary>The promoted workflow version this run executes. Set once at creation; never reassigned.</summary>
    public WorkflowVersionId WorkflowVersionId { get; }

    /// <summary>The trigger that caused this run, if any (null for a directly API-initiated run).</summary>
    public Guid? TriggerId { get; }

    /// <summary>This run's current lifecycle status.</summary>
    public RunStatus Status { get; private set; }

    /// <summary>When dispatch actually began, if it has.</summary>
    public DateTime? StartedAt { get; private set; }

    /// <summary>When this run reached a terminal status, if it has.</summary>
    public DateTime? CompletedAt { get; private set; }

    /// <summary>The run this one repeats (<c>execution.RunHistory.RerunOfRunId</c>), or null for an original run.</summary>
    public Guid? RerunOfRunId { get; }

    /// <summary>The user who started the run (<c>execution.RunHistory.StartedByUserId</c>), or null for a trigger-started run.</summary>
    public Guid? StartedByUserId { get; }

    /// <summary>Gets the email intake message the run was started for (build-email-intake Q1), or null.</summary>
    public Guid? IntakeMessageId { get; init; }

    /// <summary>Whether the run has reached a final status (Completed, Failed or Cancelled).</summary>
    public bool IsTerminal => IsTerminalStatus(Status);

    /// <summary>
    /// Constructs a freshly accepted run in <see cref="RunStatus.Queued"/> - the only status a
    /// newly constructed <see cref="WorkflowRun"/> may start in, per
    /// IWorkflowRunService.StartRunAsync's Step 3 ("Persist a RunHistory row in state 'Queued'").
    /// </summary>
    /// <param name="runId">The freshly generated identifier for this run.</param>
    /// <param name="tenantId">The tenant this run belongs to.</param>
    /// <param name="workflowVersionId">The promoted version this run will execute.</param>
    /// <param name="triggerId">The trigger that caused this run, or null for a direct API call.</param>
    /// <param name="rerunOfRunId">The run this one repeats, or null.</param>
    public WorkflowRun(RunId runId, TenantId tenantId, WorkflowVersionId workflowVersionId, Guid? triggerId, Guid? rerunOfRunId = null, Guid? startedByUserId = null)
    {
        StartedByUserId = startedByUserId;
        RerunOfRunId = rerunOfRunId;
        RunId = runId;
        TenantId = tenantId;
        WorkflowVersionId = workflowVersionId;
        TriggerId = triggerId;
        Status = RunStatus.Queued;
    }

    /// <summary>
    /// Reconstructs a <see cref="WorkflowRun"/> from a persisted row - used by the repository's
    /// read path, never by code creating a new run (see the other constructor for that).
    /// </summary>
    /// <param name="runId">The persisted run id.</param>
    /// <param name="tenantId">The persisted tenant id.</param>
    /// <param name="workflowVersionId">The persisted workflow version id.</param>
    /// <param name="triggerId">The persisted trigger id, if any.</param>
    /// <param name="status">The persisted status.</param>
    /// <param name="startedAt">The persisted start timestamp, if any.</param>
    /// <param name="completedAt">The persisted completion timestamp, if any.</param>
    /// <param name="rerunOfRunId">The persisted source run of a re-run, if any.</param>
    /// <param name="startedByUserId">The persisted starting user, if any.</param>
    public WorkflowRun(
        RunId runId,
        TenantId tenantId,
        WorkflowVersionId workflowVersionId,
        Guid? triggerId,
        RunStatus status,
        DateTime? startedAt,
        DateTime? completedAt,
        Guid? rerunOfRunId = null,
        Guid? startedByUserId = null)
    {
        StartedByUserId = startedByUserId;
        RerunOfRunId = rerunOfRunId;
        RunId = runId;
        TenantId = tenantId;
        WorkflowVersionId = workflowVersionId;
        TriggerId = triggerId;
        Status = status;
        StartedAt = startedAt;
        CompletedAt = completedAt;
    }

    /// <summary>
    /// Reconciles this run's status against a status freshly read from the live Durable Task
    /// Framework orchestration state, for GetRunAsync's single-run read. Since build-run-status-sync the
    /// Agent Runner writes Running, Paused, Retrying and the final status onto the row as they happen,
    /// so the read path no longer discovers progress: it only corrects what the Runner could not
    /// record - a final status (a run that began before finals were recorded, an engine-terminated run,
    /// an orchestration fault) and a row still at Queued/Dispatched that the engine has already started.
    /// An engine-observed unfinished status never replaces a stored unfinished status past Queued/
    /// Dispatched, because the engine cannot see Paused or Retrying (a generic wait reads as Running) and
    /// the Runner's row is the more precise truth.
    /// </summary>
    /// <param name="observedStatus">The status just read from DTF's own orchestration state.</param>
    /// <param name="observedAtUtc">The timestamp the reconciling read happened.</param>
    /// <returns><c>true</c> if the status actually changed (the caller persists it only when final);
    /// <c>false</c> if nothing changed.</returns>
    /// <remarks>
    /// Steps:
    /// 0. A run already in a terminal status is never changed (section 22, C2).
    /// 1. If the observed status equals the recorded status, report no change.
    /// 2. If both the recorded and the observed status are unfinished and the recorded one is not
    ///    Queued/Dispatched, keep the recorded status (R1 of the revision review).
    /// 3. Otherwise update Status; a final status sets CompletedAt if unset, and moving off Queued
    ///    sets StartedAt if unset.
    /// </remarks>
    public bool ReconcileObservedStatus(RunStatus observedStatus, DateTime observedAtUtc)
    {
        if (IsTerminal || observedStatus == Status)
        {
            return false;
        }

        if (!IsTerminalStatus(observedStatus) && Status is not (RunStatus.Queued or RunStatus.Dispatched))
        {
            return false;
        }

        if (StartedAt is null && observedStatus != RunStatus.Queued)
        {
            StartedAt = observedAtUtc;
        }

        Status = observedStatus;

        if (IsTerminalStatus(observedStatus) && CompletedAt is null)
        {
            CompletedAt = observedAtUtc;
        }

        return true;
    }

    /// <summary>Reports whether the given status is one of the three terminal statuses (matching
    /// <c>ref.RunStatusCodes.IsTerminal = 1</c>).</summary>
    /// <param name="status">The status to check.</param>
    /// <returns><c>true</c> for Completed, Failed, or Cancelled; otherwise <c>false</c>.</returns>
    public static bool IsTerminalStatus(RunStatus status) =>
        status is RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled;
}
