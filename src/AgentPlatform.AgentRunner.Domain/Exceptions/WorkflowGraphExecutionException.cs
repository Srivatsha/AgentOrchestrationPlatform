// File: WorkflowGraphExecutionException.cs
// Thrown by the graph interpreter (IGraphInterpreter/GraphInterpreterService) when the hard
// iteration ceiling is reached, or by INodeExecutorRegistry when no registered executor can
// handle a node type - both are execution-time failures of an otherwise structurally valid
// graph, distinct from WorkflowGraphValidationException's construction-time structural defects.

namespace AgentPlatform.AgentRunner.Domain.Exceptions;

/// <summary>Thrown when interpreting an otherwise-valid workflow graph fails at run time.</summary>
public sealed class WorkflowGraphExecutionException : Exception
{
    /// <summary>Creates the exception with a message describing the execution-time failure.</summary>
    /// <param name="message">A human-readable description of what went wrong while executing the graph.</param>
    public WorkflowGraphExecutionException(string message) : base(message)
    {
    }
}
