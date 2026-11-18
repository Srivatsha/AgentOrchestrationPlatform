// File: IRunStatusReader.cs
// The read half of the run port pair - see IRunStarter.cs for why this is split
// out as its own interface rather than folded into one IRunService.

using System.Threading;
using System.Threading.Tasks;
using AgentPlatform.Skeleton.Application.Dtos;

namespace AgentPlatform.Skeleton.Application.Interfaces;

/// <summary>Reads the current status of a previously started run.</summary>
public interface IRunStatusReader
{
    /// <summary>Fetches the current status of the given run.</summary>
    /// <param name="runId">The run identifier returned by <see cref="IRunStarter.StartRunAsync"/>.</param>
    /// <param name="cancellationToken">Signaled if the caller gives up waiting.</param>
    /// <returns>The run's current <see cref="RunStatusResult"/>.</returns>
    /// <exception cref="Exceptions.RunNotFoundException">Thrown when no run with <paramref name="runId"/> exists.</exception>
    Task<RunStatusResult> GetRunStatusAsync(string runId, CancellationToken cancellationToken);
}
