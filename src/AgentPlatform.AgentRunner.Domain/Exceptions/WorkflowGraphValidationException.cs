// File: WorkflowGraphValidationException.cs
// Thrown by WorkflowGraphDocument's constructor (and GetNode/GetOutgoingEdges lookups) when a
// graph is structurally unsound. This component owns its own copy of this exception type (rather
// than referencing build-workflow-registry's or build-walking-skeleton's identically-named type)
// because Domain takes zero ProjectReferences, per the Project structure convention - the same
// "no shared kernel yet" situation build-workflow-registry's own GraphNode.cs documents for its
// relationship to the walking skeleton's graph model.

namespace AgentPlatform.AgentRunner.Domain.Exceptions;

/// <summary>Thrown when a workflow graph document (or a lookup against one) is structurally invalid.</summary>
public sealed class WorkflowGraphValidationException : Exception
{
    /// <summary>Creates the exception with a message describing the specific structural defect.</summary>
    /// <param name="message">A human-readable description of what was wrong with the graph.</param>
    public WorkflowGraphValidationException(string message) : base(message)
    {
    }
}
