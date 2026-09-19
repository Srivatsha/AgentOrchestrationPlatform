// File: WorkflowNotFoundException.cs
// Use-case-level exception for "no graph is registered under this workflow id",
// raised by the stub registry port (IWorkflowGraphRepository) and by IRunStarter
// when it can't find a graph to start.

using System;

namespace AgentPlatform.Skeleton.Application.Exceptions;

/// <summary>Thrown when a workflow id has no graph document registered against it.</summary>
public sealed class WorkflowNotFoundException : Exception
{
    /// <summary>The workflow id that could not be found.</summary>
    public string WorkflowId { get; }

    /// <summary>Creates the exception for a specific missing workflow id.</summary>
    /// <param name="workflowId">The workflow id that was looked up and not found.</param>
    public WorkflowNotFoundException(string workflowId)
        : base($"No workflow graph registered under id '{workflowId}'.")
    {
        WorkflowId = workflowId;
    }
}
