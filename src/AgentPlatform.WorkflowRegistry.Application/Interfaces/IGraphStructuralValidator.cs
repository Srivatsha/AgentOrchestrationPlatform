// File: IGraphStructuralValidator.cs
// The port behind IWorkflowDefinitionStore.SaveDraftAsync's Step 1: "Run the server-side
// structural validator (never trust the client-side validation alone)." Kept as its own
// interface (rather than inlining the check into EfWorkflowDefinitionStore) so it can be unit
// tested with no database, and so a future richer validator (cross-node type-specific rules, once
// the Agent Toolkit's connector catalog exists) can be swapped in without touching persistence.

using AgentPlatform.WorkflowRegistry.Domain.Entities;

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>Performs server-side structural validation of a workflow graph document.</summary>
public interface IGraphStructuralValidator
{
    /// <summary>
    /// Validates a graph document's structure, throwing on any blocking issue.
    /// </summary>
    /// <param name="graph">The graph document to validate. Note that
    /// <see cref="WorkflowGraphDocument"/>'s own constructor already enforces the base structural
    /// invariants (non-empty, no duplicate ids, no dangling edges, no unreachable nodes) - a
    /// validator implementation adds whatever this component decides belongs at the "saving a
    /// draft" boundary specifically, on top of those.</param>
    /// <exception cref="Domain.Exceptions.WorkflowGraphValidationException">Thrown when validation
    /// finds a blocking issue.</exception>
    void Validate(WorkflowGraphDocument graph);
}
