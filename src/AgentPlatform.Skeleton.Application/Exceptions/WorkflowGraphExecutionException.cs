// File: WorkflowGraphExecutionException.cs
// Raised by the graph-walking algorithm itself (GraphWalkerService) when execution
// cannot continue safely - either the hard iteration ceiling was hit, or no
// registered node executor exists for a node type actually present in the graph.
// Distinct from Domain's WorkflowGraphValidationException, which is about the
// graph's static shape; this one is about a runtime walking failure.

using System;

namespace AgentPlatform.Skeleton.Application.Exceptions;

/// <summary>Thrown when the graph-walking algorithm cannot safely continue interpreting a run.</summary>
public sealed class WorkflowGraphExecutionException : Exception
{
    /// <summary>Creates the exception with a description of exactly what stopped execution.</summary>
    /// <param name="message">A specific, actionable description (e.g. the iteration count and ceiling, or the unhandled node type).</param>
    public WorkflowGraphExecutionException(string message)
        : base(message)
    {
    }
}
