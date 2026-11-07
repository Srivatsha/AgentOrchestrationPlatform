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
}
