// File: IRunStatusRecorder.cs
// Records a run's lifecycle status in execution.RunHistory as it happens. Before this port,
// execution.RunHistory changed only when the Gateway read a run, so a run nobody opened stayed
// Running (or Queued) forever and every list, filter and metric built on the table was wrong.
// The Runner is the one component that sees every transition, so it is the writer.

using AgentPlatform.AgentRunner.Application.Models;

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>Writes a run's current status, never moving a finished run back to an unfinished one.</summary>
public interface IRunStatusRecorder
{
    /// <summary>
    /// Records <paramref name="status"/> for the run with the given orchestration instance id.
    /// </summary>
    /// <param name="orchestrationInstanceId">The engine instance id, which is the RunId for a top-level run; anything that is not a GUID is ignored.</param>
    /// <param name="status">The status to record.</param>
    /// <param name="outputPayloadJson">For a final status, the run's recorded output; ignored otherwise. The first output recorded for a run wins.</param>
    /// <param name="cancellationToken">Propagates cancellation.</param>
    /// <param name="yieldToPaused">Set by the retry path (a Retrying write, or the Running write at the start of attempt 2 or later). Such a write leaves a Paused row alone, so a parallel branch that is retrying cannot hide a sibling branch that is still waiting on an approval. The resume-from-event Running write leaves this false.</param>
    /// <returns><see langword="true"/> if a row changed; <see langword="false"/> when the run has no row (a sub-workflow), or is already final, or already had that status. A replayed or retried call is therefore harmless.</returns>
    Task<bool> RecordAsync(string orchestrationInstanceId, RecordedRunStatus status, string? outputPayloadJson, CancellationToken cancellationToken, bool yieldToPaused = false);

    /// <summary>
    /// Records a FINAL status together with the failure the run ended on (build-run-failure-status), so
    /// <c>execution.RunOutputs.ErrorCategory</c> and <c>ErrorDetail</c> are filled for a run that stopped on a failed step.
    /// </summary>
    /// <param name="orchestrationInstanceId">The engine instance id, which is the RunId for a top-level run; anything that is not a GUID is ignored.</param>
    /// <param name="status">The final status to record.</param>
    /// <param name="outputPayloadJson">The run's recorded output; the first output recorded for a run wins.</param>
    /// <param name="errorCategory">The failure category (at most 50 characters), or null.</param>
    /// <param name="errorDetail">The failed step's own message, already shortened to its first line and capped; never a secret or a stack trace. Or null.</param>
    /// <param name="cancellationToken">Propagates cancellation.</param>
    /// <returns>As <see cref="RecordAsync"/>.</returns>
    /// <remarks>
    /// A default member so an implementation that predates it (a test double, say) keeps compiling: by default the failure
    /// columns are dropped and this is exactly <see cref="RecordAsync"/>. The SQL recorder overrides it.
    /// </remarks>
    Task<bool> RecordFinalAsync(string orchestrationInstanceId, RecordedRunStatus status, string? outputPayloadJson, string? errorCategory, string? errorDetail, CancellationToken cancellationToken) =>
        RecordAsync(orchestrationInstanceId, status, outputPayloadJson, cancellationToken);
}
