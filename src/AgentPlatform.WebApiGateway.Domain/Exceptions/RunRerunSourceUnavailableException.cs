// File: RunRerunSourceUnavailableException.cs
// Thrown when a run cannot be run again because its original input was not retained. The run row
// exists but execution.RunInputs has nothing for it, so there is nothing to replay faithfully;
// starting a run with an empty input instead would silently change what the user asked for.

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>The source run's input is not available, so it cannot be repeated.</summary>
public sealed class RunRerunSourceUnavailableException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="runId">The source run's id.</param>
    public RunRerunSourceUnavailableException(string runId)
        : base($"Run '{runId}' has no stored input, so it cannot be run again.")
    {
    }
}
