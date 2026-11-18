// File: IRunStarter.cs
// One half of the port pair "start a run / read its status" that both the Runner
// and the WebApi code against, per this chunk's brief. Split from IRunStatusReader
// as two interfaces (ISP) rather than one IRunService, because the WebApi's start
// endpoint and status endpoint have no reason to share a dependency - a future
// read-only reporting surface could depend on IRunStatusReader alone.

using System.Threading;
using System.Threading.Tasks;
using AgentPlatform.Skeleton.Application.Dtos;

namespace AgentPlatform.Skeleton.Application.Interfaces;

/// <summary>Starts a new run of a workflow's graph.</summary>
public interface IRunStarter
{
    /// <summary>Begins executing the given workflow's graph as a new run.</summary>
    /// <param name="request">Which workflow to run and its input payload.</param>
    /// <param name="cancellationToken">Signaled if the caller gives up waiting for the run to be accepted.</param>
    /// <returns>The new run's identifier.</returns>
    /// <exception cref="Exceptions.WorkflowNotFoundException">Thrown when <see cref="StartRunRequest.WorkflowId"/> has no registered graph.</exception>
    Task<StartRunResult> StartRunAsync(StartRunRequest request, CancellationToken cancellationToken);
}
