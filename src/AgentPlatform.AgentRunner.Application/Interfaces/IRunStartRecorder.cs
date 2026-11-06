// File: IRunStartRecorder.cs
// Records that the engine picked up a dispatched run. execution.RunHistory otherwise only changes
// when the Gateway reads a run, so a scheduled or webhook run nobody reads stays Queued, and the
// Credential Broker, which refuses any run not marked Running, fails its first HTTP node.

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>Marks a dispatched run as running.</summary>
public interface IRunStartRecorder
{
    /// <summary>
    /// Moves the run from Queued to Running if it has a row in that state, and otherwise does
    /// nothing: a sub-workflow has no row, and a replayed or retried call finds it already moved.
    /// </summary>
    /// <param name="orchestrationInstanceId">The engine instance id, which is the RunId for a top-level run.</param>
    /// <param name="cancellationToken">Propagates cancellation.</param>
    Task MarkRunningAsync(string orchestrationInstanceId, CancellationToken cancellationToken);
}
