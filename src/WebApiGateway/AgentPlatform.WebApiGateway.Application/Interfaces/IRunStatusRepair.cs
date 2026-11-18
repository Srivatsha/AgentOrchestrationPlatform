// File: IRunStatusRepair.cs
// The three small ports the one-off run-status repair (RunStatusRepairService) is built from.
// build-run-status-sync: rows written before the Runner recorded final statuses can sit in a
// non-final status forever when nobody opened the run. The repair asks the engine what really
// happened and writes only a FINAL status, through the same guarded write the Runner uses.

using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>What the engine says about one run's instance.</summary>
/// <param name="Status">The status the Gateway maps the engine state to (the same mapping a single read uses).</param>
/// <param name="OutputPayloadJson">The recorded output, once the instance has completed.</param>
/// <param name="CreatedAtUtc">When the engine created the instance.</param>
/// <param name="CompletedAtUtc">When the engine finished it; <see langword="null"/> while it is still running.</param>
public sealed record EngineRunObservation(RunStatus Status, string? OutputPayloadJson, DateTime? CreatedAtUtc, DateTime? CompletedAtUtc);

/// <summary>A run row whose stored status is not final.</summary>
/// <param name="RunId">The run.</param>
/// <param name="TenantId">Its tenant.</param>
/// <param name="StoredStatus">The status in <c>execution.RunHistory</c>.</param>
/// <param name="StartedAt">Its stored StartedAt (null if never set); with the run id it is the paging cursor.</param>
public sealed record StuckRun(RunId RunId, TenantId TenantId, RunStatus StoredStatus, DateTime? StartedAt = null);

/// <summary>Reads the engine's own state for a run, with its timestamps.</summary>
public interface IEngineRunObserver
{
    /// <summary>Observes the engine instance of a run.</summary>
    /// <param name="runId">The run (its engine instance id).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The observation, or <see langword="null"/> when the engine has no instance for the run.</returns>
    Task<EngineRunObservation?> ObserveAsync(RunId runId, CancellationToken cancellationToken = default);
}

/// <summary>Finds run rows stuck in a non-final status, across tenants (an operator tool, never a request path).</summary>
public interface IStuckRunSource
{
    /// <summary>Lists runs whose stored status is not Completed, Failed or Cancelled, oldest first.</summary>
    /// <param name="max">The most rows to return.</param>
    /// <param name="after">When given, only rows that sort strictly after this one (by StartedAt, then RunId), so repeated calls page forward past rows the caller chose to skip.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Up to <paramref name="max"/> rows.</returns>
    Task<IReadOnlyList<StuckRun>> ListNonFinalAsync(int max, StuckRun? after = null, CancellationToken cancellationToken = default);
}

/// <summary>Writes a final status found by the repair, guarded so it can never touch a row that is already final.</summary>
public interface IRunStatusRepairWriter
{
    /// <summary>Moves one non-final run to a final status, with its output.</summary>
    /// <param name="run">The stuck run.</param>
    /// <param name="observation">What the engine reported; its status is final.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns><see langword="true"/> if the row changed; <see langword="false"/> if it was already final or has gone.</returns>
    Task<bool> ApplyFinalAsync(StuckRun run, EngineRunObservation observation, CancellationToken cancellationToken = default);
}
