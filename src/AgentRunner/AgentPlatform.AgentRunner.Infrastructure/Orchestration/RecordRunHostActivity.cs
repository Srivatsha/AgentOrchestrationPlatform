// File: RecordRunHostActivity.cs
// The DTF activity that records where a run executes (build-run-origin, ADR 0005 section 3.3): scheduled at run start and after each wait
// resumes, ONLY for a run whose input says RecordsRunHost (WorkflowRunInput), which the Gateway sets from this build on. A run in flight
// from before carries no flag, so it issues exactly the commands it always did and replays unchanged.
//
// The identity is read here, in the activity, because the Runner that executes the activity is "where the run is". The write is
// idempotent per (RunId, Sequence), and a failed write is logged and swallowed: provenance must never fail a run.

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;

using DurableTask.Core;

using Microsoft.Extensions.Logging;

/// <summary>Input to <see cref="RecordRunHostActivity"/>.</summary>
/// <param name="TenantId">The run's tenant.</param>
/// <param name="RunId">The top-level run id.</param>
/// <param name="Sequence">1 for the start, then one more for each resume, assigned by the orchestrator in history order.</param>
/// <param name="Reason">"Start" or "Resume".</param>
/// <param name="WaitKind">"Approval" or "Timer" for a resume; null for the start.</param>
public sealed record RunHostRecord(Guid TenantId, Guid RunId, int Sequence, string Reason, string? WaitKind);

/// <summary>Writes one run-host record through <see cref="IRunHostRecorder"/> using this process's identity.</summary>
public sealed class RecordRunHostActivity : AsyncTaskActivity<RunHostRecord, bool>
{
    private readonly IRunHostRecorder _recorder;
    private readonly RunnerIdentity _identity;
    private readonly ILogger<RecordRunHostActivity> _logger;

    /// <summary>Creates the activity.</summary>
    /// <param name="recorder">The writer.</param>
    /// <param name="identity">This Runner's identity.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public RecordRunHostActivity(IRunHostRecorder recorder, RunnerIdentity identity, ILogger<RecordRunHostActivity> logger)
    {
        _recorder = recorder;
        _identity = identity;
        _logger = logger;
    }

    /// <summary>Records the host row.</summary>
    /// <param name="context">The DTF task context.</param>
    /// <param name="record">What to record.</param>
    /// <returns>True when a row was inserted; false when already recorded or when the write failed.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Ask the recorder to insert (RunId, Sequence) with this Runner's identity; it skips an existing row.
    /// 2. A failure is logged and swallowed, so the run is never failed by its own provenance record.
    /// </remarks>
    protected override async Task<bool> ExecuteAsync(TaskContext context, RunHostRecord record)
    {
        try
        {
            return await _recorder.RecordAsync(record.TenantId, record.RunId, record.Sequence, record.Reason, record.WaitKind, _identity, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not record the host of run {RunId} (sequence {Sequence}): {FailureType}.", record.RunId, record.Sequence, ex.GetType().Name);
            return false;
        }
    }
}
