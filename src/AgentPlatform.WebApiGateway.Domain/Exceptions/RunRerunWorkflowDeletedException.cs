// File: RunRerunWorkflowDeletedException.cs
// Thrown when a run is run again but its workflow has since been (soft) deleted. The run row and its
// history stay readable, and still show the workflow's name, because deleting a workflow must not
// destroy the record of what ran. Running it again is refused: a deleted workflow is gone as far as
// the platform is concerned.

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>The source run's workflow has been deleted, so the run cannot be repeated.</summary>
public sealed class RunRerunWorkflowDeletedException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="runId">The source run's id.</param>
    /// <param name="workflowName">The deleted workflow's name, when known.</param>
    public RunRerunWorkflowDeletedException(string runId, string? workflowName)
        : base($"Run '{runId}' cannot be run again because its workflow{(workflowName is null ? string.Empty : $" '{workflowName}'")} has been deleted.")
    {
    }
}
