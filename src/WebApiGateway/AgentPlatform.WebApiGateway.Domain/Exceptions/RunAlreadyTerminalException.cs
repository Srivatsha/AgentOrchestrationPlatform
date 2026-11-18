// File: RunAlreadyTerminalException.cs
// Thrown when a cancellation is requested for a run that has already finished (Completed, Failed or
// Cancelled). Mapped to HTTP 409 by RunsController: the request is well-formed but the run's state no
// longer allows it. The message states the run's status, which the caller can already read.

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>A run in a terminal status cannot be cancelled.</summary>
public sealed class RunAlreadyTerminalException : Exception
{
    /// <summary>Gets the run that was already finished.</summary>
    public string RunId { get; }

    /// <summary>Gets the terminal status the run is in.</summary>
    public string Status { get; }

    /// <summary>Creates the exception.</summary>
    /// <param name="runId">The run's id.</param>
    /// <param name="status">Its terminal status.</param>
    public RunAlreadyTerminalException(string runId, string status)
        : base($"Run '{runId}' has already finished ({status}) and cannot be cancelled.")
    {
        RunId = runId;
        Status = status;
    }
}
