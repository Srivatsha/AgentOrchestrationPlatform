// File: WorkflowGraphValidationException.cs
// Thrown by WorkflowGraphDocument's constructor (and the Application-level structural validator
// built on top of it) when a graph is not well-formed. IWorkflowDefinitionStore.SaveDraftAsync's
// server-side validation step surfaces exactly this exception - never trusting a client's own
// validation to have already caught it.

namespace AgentPlatform.WorkflowRegistry.Domain.Exceptions;

/// <summary>Thrown when a workflow graph document fails structural validation.</summary>
public sealed class WorkflowGraphValidationException : Exception
{
    /// <summary>Creates the exception with a message describing exactly which structural rule was violated.</summary>
    /// <param name="message">A human-readable description of the specific violation.</param>
    public WorkflowGraphValidationException(string message) : base(message)
    {
    }
}
