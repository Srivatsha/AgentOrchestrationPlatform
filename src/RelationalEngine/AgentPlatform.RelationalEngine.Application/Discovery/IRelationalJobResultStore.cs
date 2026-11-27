// File: IRelationalJobResultStore.cs
// Where a Runner claims and finishes a Relational job (threat model R42, R43, R44, E5; connection-wizard.md 5.6.2, control W40). The Runner may not write definition versions (C40), so it stores
// the metadata-only proposal of an introspection on the job row; the Platform API reads it (it never connects, R40) and creates the Draft definition version AS THE REQUESTING USER. A Test job
// stores a result code, warning codes and the elapsed time on the same row (connectors.RelationalIntrospectionJobs.JobKind). Every write is a conditional update (WHERE Status = ... and the job's
// own tenant, connection and revision; project connections part b adds the QueryTest job: its payload is taken (sample values cleared in the same statement) and its result stored with a purge time), so a job is claimed and completed at most once and a job row of another tenant is never touched (the same not-found as a missing one).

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

    /// <summary>build-project-connections-b L2: completes a Running LinkLoginCheck job with ONE conditional update of Status, CompletedAt, OutcomeCode, WarningCodes (the write-right codes), the elapsed time and TestedTargetSha256 (null unless the Runner pinned the target and connected). No proposal, counts or Truncated.</summary>
    /// <param name="target">The ids of the job, including its link revision.</param>
    /// <param name="result">The check result (code, warnings, elapsed, evidence hash).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the Running job was completed; false for a foreign, missing, not-Running or not-LinkLoginCheck job, or a target with no link revision. The default (test doubles) completes nothing.</returns>
    Task<bool> CompleteLinkLoginCheckAsync(RelationalJobTarget target, ConnectionTestResult result, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>SE-B07: takes the payload of a CLAIMED query test job and, in the same single statement, sets its SampleValuesJson to NULL (the values live only until claimed; the returned copy is the only one left).</summary>
    /// <param name="target">The ids of the Running QueryTest job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The payload (with the sample values as they were), or null when the job is not a Running QueryTest job of this tenant or has no payload row.</returns>
    Task<QueryTestPayload?> TakeQueryTestPayloadAsync(RelationalJobTarget target, CancellationToken cancellationToken);

    /// <summary>Completes a Running query test job: the job row (Completed for OK, else Failed, with the code and elapsed time) and then, when a result is given, ResultJson and ResultPurgeAfter on the payload row, in one transaction.</summary>
    /// <param name="target">The ids of the job.</param>
    /// <param name="outcome">The outcome; a null ResultJson stores no result.</param>
    /// <param name="purgeAfter">When the result is purged (now + 15 minutes).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the Running job was completed; false for a foreign, missing or not-Running job (nothing is stored then).</returns>
    Task<bool> CompleteQueryTestAsync(RelationalJobTarget target, QueryTestOutcome outcome, DateTime purgeAfter, CancellationToken cancellationToken);

    /// <summary>Marks Pending and Running jobs older than the cut-off Expired (a claim that never completed, or a request no Runner took), so the one-open-job index frees the connection. For query tests it also nulls ResultJson past ResultPurgeAfter and SampleValuesJson of every query test job that is no longer Pending (SE-B04).</summary>
    /// <param name="olderThan">How old a job's request must be.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The number of jobs expired.</returns>
    Task<int> ExpireStaleAsync(TimeSpan olderThan, CancellationToken cancellationToken);
}
