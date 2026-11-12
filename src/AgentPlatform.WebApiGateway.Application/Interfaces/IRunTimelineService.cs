// File: IRunTimelineService.cs
// The ports behind GET /api/v1/runs/{runId}/timeline. Split three ways (ISP / DIP) so the
// interpretation logic - the part worth testing - depends on no SDK:
//   IRunTraceSource        raw engine facts (Durable Task history + terminal output)
//   IRunApprovalWaitReader the pending human approval for a run, if any
//   IRunTimelineService    composes them with the run reader into a RunTimeline

using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Raw facts about a run from the execution engine.</summary>
/// <param name="HistoryJson">The orchestration's history events as a JSON array, or null if the engine has none (not started yet).</param>
/// <param name="FailureOutput">For an orchestration that crashed (as opposed to a workflow that ran and failed), the engine's failure text.</param>
public sealed record RunTrace(string? HistoryJson, string? FailureOutput, DateTime? EngineStartedAt = null, DateTime? EngineCompletedAt = null);

/// <summary>Reads engine-level facts for a run. Callers must have tenant-checked the run first.</summary>
public interface IRunTraceSource
{
    /// <summary>Reads the run's history, or an empty trace if the engine has no record of it yet.</summary>
    Task<RunTrace> GetTraceAsync(RunId runId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the history of an engine instance by its instance id (a sub-workflow child, whose id is not a run id).
    /// The caller must only pass ids it read from an already tenant-checked parent history.
    /// </summary>
    /// <param name="instanceId">The engine instance id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The trace, or an empty trace when the engine has no record of it.</returns>
    /// <exception cref="NotSupportedException">The source cannot read by instance id (the default); callers treat any exception as "cannot read" and fail closed.</exception>
    Task<RunTrace> GetInstanceTraceAsync(string instanceId, CancellationToken cancellationToken = default) =>
        Task.FromException<RunTrace>(new NotSupportedException("This trace source cannot read a history by instance id."));

    /// <summary>
    /// Lists the engine instances started as sub-workflows by an instance (the engine's own parent link, which is
    /// authoritative; the parent's history records a started child with an empty instance id).
    /// </summary>
    /// <param name="parentInstanceId">The parent engine instance id, read from an already tenant-checked history.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The direct children's instance ids; empty when none exist (yet).</returns>
    /// <exception cref="NotSupportedException">The source cannot list children (the default); callers treat any exception as "cannot read" and fail closed.</exception>
    Task<IReadOnlyList<string>> GetChildInstanceIdsAsync(string parentInstanceId, CancellationToken cancellationToken = default) =>
        Task.FromException<IReadOnlyList<string>>(new NotSupportedException("This trace source cannot list sub-workflow instances."));
}

/// <summary>Reads the human approval a run is currently waiting on.</summary>
public interface IRunApprovalWaitReader
{
    /// <summary>Returns the run's oldest pending approval within the tenant, or null.</summary>
    Task<RunApprovalWait?> GetPendingAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default);
}

/// <summary>Builds the live run view's read model.</summary>
public interface IRunTimelineService
{
    /// <summary>Builds a run's timeline, tenant-scoped.</summary>
    /// <exception cref="Domain.Exceptions.RunNotFoundException">No such run for this tenant (identical for another tenant's run).</exception>
    Task<RunTimeline> GetTimelineAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default);
}
