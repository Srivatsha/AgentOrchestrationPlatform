// File: IRunHostRecorder.cs
// Port for recording where a run executed (build-run-origin, ADR 0005 section 3.3): one row at run start and one after each
// wait resumes, written to execution.RunExecutionHosts by the Runner that picked the work up.

using AgentPlatform.AgentRunner.Application.Models;

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>Writes one run-host record, idempotent per (run, sequence).</summary>
public interface IRunHostRecorder
{
    /// <summary>Records that <paramref name="runId"/> executed on <paramref name="host"/> at <paramref name="sequence"/>.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="runId">The run (top-level instance id).</param>
    /// <param name="sequence">1 for the start, then 2, 3 ... for each resume after a wait.</param>
    /// <param name="reason">"Start" or "Resume".</param>
    /// <param name="waitKind">For a resume, "Approval" or "Timer"; null for the start.</param>
    /// <param name="host">The Runner identity to record.</param>
    /// <param name="cancellationToken">Propagates cancellation.</param>
    /// <returns>True when a row was inserted; false when that (run, sequence) already had one (a replayed or retried call).</returns>
    Task<bool> RecordAsync(Guid tenantId, Guid runId, int sequence, string reason, string? waitKind, RunnerIdentity host, CancellationToken cancellationToken);
}
