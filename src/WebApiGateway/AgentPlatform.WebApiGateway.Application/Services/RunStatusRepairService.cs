// File: RunStatusRepairService.cs
// The one-off repair for run rows stuck in a non-final status (build-run-status-sync). Before the
// Runner recorded final statuses, a run nobody opened never left Running. This asks the engine
// what happened and writes only a final status. It is safe to repeat: a repaired row is final, so
// the next run finds nothing to do for it, and the write itself refuses a final row.
//
// DRY RUN BY DEFAULT: nothing is written unless apply is true. The hosting tool adds further guards
// (explicit connection string, database name confirmation) so it cannot touch a shared database by accident.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Entities;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>What the repair did, or would do, for one run.</summary>
public enum RepairAction
{
    /// <summary>The engine shows the run still going (or paused or retrying); nothing to fix.</summary>
    StillRunning,

    /// <summary>The engine has no instance for this run, so its true status is unknowable; left as is.</summary>
    NoEngineInstance,

    /// <summary>Dry run: the row would be moved to the observed final status.</summary>
    WouldUpdate,

    /// <summary>The row was moved to the observed final status.</summary>
    Updated,

    /// <summary>The row became final between the listing and the write (a concurrent writer); left as that writer set it.</summary>
    AlreadyFinal,

    /// <summary>The engine read or the write failed; the row is left as is.</summary>
    Error,
}

/// <summary>One run's repair outcome.</summary>
/// <param name="RunId">The run.</param>
/// <param name="StoredStatus">The status the row had.</param>
/// <param name="ObservedStatus">The status the engine reported, if it was read.</param>
/// <param name="Action">What happened or would happen.</param>
public sealed record RunRepairEntry(RunId RunId, RunStatus StoredStatus, RunStatus? ObservedStatus, RepairAction Action);

/// <summary>The repair's report: every row considered, and counts per action.</summary>
/// <param name="Applied">Whether writes were enabled.</param>
/// <param name="Entries">One entry per non-final row considered.</param>
public sealed record RunStatusRepairReport(bool Applied, IReadOnlyList<RunRepairEntry> Entries)
{
    /// <summary>How many entries have the given action.</summary>
    /// <param name="action">The action to count.</param>
    /// <returns>The count.</returns>
    public int Count(RepairAction action) => Entries.Count(e => e.Action == action);
}

/// <summary>Finds run rows stuck in a non-final status and moves them to the status the engine reports.</summary>
public sealed class RunStatusRepairService
{
    private const int PageSize = 500;

    private readonly IStuckRunSource _source;
    private readonly IEngineRunObserver _observer;
    private readonly IRunStatusRepairWriter _writer;
    private readonly ILogger<RunStatusRepairService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="source">Lists the non-final rows.</param>
    /// <param name="observer">Reads the engine's state.</param>
    /// <param name="writer">Writes a final status, guarded.</param>
    /// <param name="logger">Logs every row changed, and every row that could not be.</param>
    public RunStatusRepairService(IStuckRunSource source, IEngineRunObserver observer, IRunStatusRepairWriter writer, ILogger<RunStatusRepairService> logger)
    {
        _source = source;
        _observer = observer;
        _writer = writer;
        _logger = logger;
    }

    /// <summary>Runs the repair.</summary>
    /// <param name="apply">False (the default for the hosting tool) only reports; true writes.</param>
    /// <param name="max">The most ACTIONABLE rows (engine shows a final status, or the read or write failed) to handle in this pass. Rows the engine shows still going, and rows with no engine instance, are skipped without using up the budget, so repeated passes always progress past them.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The report.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Page through the rows whose stored status is not final, oldest first, with a keyset cursor
    ///    (StartedAt, RunId) so rows already looked at are never listed again within the pass.
    /// 2. For each, read the engine's state. No instance, or an instance still going, is left alone
    ///    and does not count against max.
    /// 3. If the engine is final: in a dry run, report WouldUpdate; when applying, write the final
    ///    status with the engine's own timestamps and output through the guarded writer, and log the
    ///    change. A row that turned final in the meantime reports AlreadyFinal. These count against max.
    /// 4. One run failing (engine read or write error) is logged and reported as Error (counts against
    ///    max, which also bounds a persistent failure); the pass goes on.
    /// 5. Stop when max actionable rows were handled or no rows remain.
    /// </remarks>
    public async Task<RunStatusRepairReport> RunAsync(bool apply, int max, CancellationToken cancellationToken = default)
    {
        var entries = new List<RunRepairEntry>();
        var actionable = 0;
        StuckRun? cursor = null;

        while (actionable < max)
        {
            var page = await _source.ListNonFinalAsync(PageSize, cursor, cancellationToken).ConfigureAwait(false);
            if (page.Count == 0)
            {
                break;
            }

            foreach (var run in page)
            {
                if (actionable >= max)
                {
                    break;
                }

                var entry = await RepairOneAsync(run, apply, cancellationToken).ConfigureAwait(false);
                entries.Add(entry);
                if (entry.Action is not (RepairAction.StillRunning or RepairAction.NoEngineInstance))
                {
                    actionable++;
                }
            }

            cursor = page[page.Count - 1];
            if (page.Count < PageSize)
            {
                break;
            }
        }

        return new RunStatusRepairReport(apply, entries);
    }

    private async Task<RunRepairEntry> RepairOneAsync(StuckRun run, bool apply, CancellationToken cancellationToken)
    {
        try
        {
            var observation = await _observer.ObserveAsync(run.RunId, cancellationToken).ConfigureAwait(false);
            if (observation is null)
            {
                return new RunRepairEntry(run.RunId, run.StoredStatus, null, RepairAction.NoEngineInstance);
            }

            if (!WorkflowRun.IsTerminalStatus(observation.Status))
            {
                return new RunRepairEntry(run.RunId, run.StoredStatus, observation.Status, RepairAction.StillRunning);
            }

            if (!apply)
            {
                return new RunRepairEntry(run.RunId, run.StoredStatus, observation.Status, RepairAction.WouldUpdate);
            }

            var changed = await _writer.ApplyFinalAsync(run, observation, cancellationToken).ConfigureAwait(false);
            if (changed)
            {
                _logger.LogInformation("Repaired run {RunId} (tenant {TenantId}): {Stored} -> {Observed}.", run.RunId, run.TenantId, run.StoredStatus, observation.Status);
            }

            return new RunRepairEntry(run.RunId, run.StoredStatus, observation.Status, changed ? RepairAction.Updated : RepairAction.AlreadyFinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not repair run {RunId}; its row is left as is.", run.RunId);
            return new RunRepairEntry(run.RunId, run.StoredStatus, null, RepairAction.Error);
        }
    }
}
