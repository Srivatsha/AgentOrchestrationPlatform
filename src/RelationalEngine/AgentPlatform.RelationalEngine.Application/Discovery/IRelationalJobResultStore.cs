// File: IRelationalJobResultStore.cs
// Where a Runner claims and finishes a Relational job (threat model R42, R43, R44, E5; connection-wizard.md 5.6.2, control W40). The Runner may not write definition versions (C40), so it stores
// the metadata-only proposal of an introspection on the job row; the Platform API reads it (it never connects, R40) and creates the Draft definition version AS THE REQUESTING USER. A Test job
// stores a result code, warning codes and the elapsed time on the same row (connectors.RelationalIntrospectionJobs.JobKind). Every write is a conditional update (WHERE Status = ... and the job's
// own tenant, connection and revision), so a job is claimed and completed at most once and a job row of another tenant is never touched (the same not-found as a missing one).

using AgentPlatform.RelationalEngine.Application.Execution;

namespace AgentPlatform.RelationalEngine.Application.Discovery;

/// <summary>Claims and stores the outcome of Relational jobs.</summary>
public interface IRelationalJobResultStore
{
    /// <summary>Marks a Pending job Running (the Runner's claim); a conditional update, so two Runners cannot both claim it.</summary>
    /// <param name="target">The ids of the job.</param>
    /// <param name="runnerId">The Runner instance identifier (at most 100 characters).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when this caller claimed the job; false for a foreign, missing, already-claimed or finished job.</returns>
    Task<bool> TryClaimAsync(RelationalJobTarget target, string runnerId, CancellationToken cancellationToken);

    /// <summary>Claims the oldest Pending job of any kind (the Runner's poll): a short transaction that selects with UPDLOCK and READPAST and then runs the same conditional update.</summary>
    /// <param name="runnerId">The Runner instance identifier (at most 100 characters).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The claimed job's ids (and kind), or null when nothing is pending.</returns>
    Task<RelationalJobTarget?> ClaimNextAsync(string runnerId, CancellationToken cancellationToken);

    /// <summary>Completes a Running introspection job with its outcome code, counts and the proposal manifest text (null for a failure).</summary>
    /// <param name="target">The ids of the job.</param>
    /// <param name="outcome">The discovery outcome (code, counts, proposal).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the Running job was completed; false for a foreign, missing or not-Running job.</returns>
    Task<bool> CompleteAsync(RelationalJobTarget target, DiscoveryOutcome outcome, CancellationToken cancellationToken);

    /// <summary>Completes a Running Test job with its result code, warning codes and elapsed time.</summary>
    /// <param name="target">The ids of the job.</param>
    /// <param name="result">The test result.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the Running job was completed; false for a foreign, missing or not-Running job.</returns>
    Task<bool> CompleteTestAsync(RelationalJobTarget target, ConnectionTestResult result, CancellationToken cancellationToken);

    /// <summary>Marks Pending and Running jobs older than the cut-off Expired (a claim that never completed, or a request no Runner took), so the one-open-job index frees the connection.</summary>
    /// <param name="olderThan">How old a job's request must be.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The number of jobs expired.</returns>
    Task<int> ExpireStaleAsync(TimeSpan olderThan, CancellationToken cancellationToken);
}
