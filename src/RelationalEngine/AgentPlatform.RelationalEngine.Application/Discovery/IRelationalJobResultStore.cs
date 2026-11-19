// File: IRelationalJobResultStore.cs
// Where a Runner writes the RESULT of an introspection job (threat model R42, R43, R44, E5). The Runner may not write definition versions (C40), so it stores
// the metadata-only proposal on the job row; the Platform API reads it (it never connects, R40) and creates the Draft definition version AS THE REQUESTING
// USER. The write is a conditional update (WHERE Status = 'Running' and the job's own tenant, connection and revision), so a job completes at most once and a
// job row of another tenant is never touched (the same not-found as a missing one).

using AgentPlatform.RelationalEngine.Application.Execution;

namespace AgentPlatform.RelationalEngine.Application.Discovery;

/// <summary>Stores the outcome of an introspection job.</summary>
public interface IRelationalJobResultStore
{
    /// <summary>Marks a Pending job Running (the Runner's claim); a conditional update, so two Runners cannot both claim it.</summary>
    /// <param name="target">The ids of the job.</param>
    /// <param name="runnerId">The Runner instance identifier (at most 100 characters).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when this caller claimed the job; false for a foreign, missing, already-claimed or finished job.</returns>
    Task<bool> TryClaimAsync(RelationalJobTarget target, string runnerId, CancellationToken cancellationToken);

    /// <summary>Completes a Running job with its outcome code, counts and the proposal manifest text (null for a failure).</summary>
    /// <param name="target">The ids of the job.</param>
    /// <param name="outcome">The discovery outcome (code, counts, proposal).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the Running job was completed; false for a foreign, missing or not-Running job.</returns>
    Task<bool> CompleteAsync(RelationalJobTarget target, DiscoveryOutcome outcome, CancellationToken cancellationToken);
}
