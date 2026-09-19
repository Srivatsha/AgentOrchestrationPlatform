// File: WorkflowGraphValidationException.cs
// Domain-specific exception raised when a WorkflowGraphDocument is constructed from
// data that does not form a well-formed, walkable graph (e.g. an edge pointing at a
// node that does not exist). Kept in its own file/type - rather than reusing
// ArgumentException - so callers (Application's mapping code, Infrastructure's
// registry stub) can catch exactly "the graph itself is broken" without also
// swallowing unrelated argument-validation bugs elsewhere.

using System;

namespace AgentPlatform.Skeleton.Domain.Exceptions;

/// <summary>
/// Thrown when a workflow graph document fails structural validation - for example
/// a missing start node, a dangling edge endpoint, or a duplicate node identifier.
/// </summary>
public sealed class WorkflowGraphValidationException : Exception
{
    /// <summary>
    /// Creates the exception with a human-readable description of exactly which
    /// structural rule the graph violated.
    /// </summary>
    /// <param name="message">A specific, actionable description of the violation (e.g. which node/edge id).</param>
    public WorkflowGraphValidationException(string message)
        : base(message)
    {
    }
}
