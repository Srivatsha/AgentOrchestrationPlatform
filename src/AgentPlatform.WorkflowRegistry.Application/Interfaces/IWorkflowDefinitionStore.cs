// File: IWorkflowDefinitionStore.cs
// The literal contract from component-technical-specification.md §4's Core contracts block,
// unchanged in signature. Implemented in Infrastructure/Persistence/EfWorkflowDefinitionStore.cs
// against the real registry.WorkflowDefinitions/WorkflowVersions tables.

using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>
/// Versioned storage for workflow graph documents. A version, once promoted, is immutable -
/// edits always create a new version.
/// </summary>
public interface IWorkflowDefinitionStore : IWorkflowVersionReader
{
    /// <summary>
    /// Saves a new draft version of a workflow graph.
    /// </summary>
    /// <param name="workflowId">The workflow this draft belongs to.</param>
    /// <param name="graph">The graph document to save. Already structurally valid per Domain's
    /// own <see cref="WorkflowGraphDocument"/> constructor, but this method still runs the
    /// server-side structural validator itself - never trust the caller alone.</param>
    /// <param name="author">The user saving this draft.</param>
    /// <returns>The identifier of the saved (or, on a no-op, pre-existing) version.</returns>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">Thrown when
    /// <paramref name="workflowId"/> does not resolve to a workflow visible to the current tenant.</exception>
    /// <exception cref="Domain.Exceptions.WorkflowGraphValidationException">Thrown when server-side
    /// structural validation rejects <paramref name="graph"/>.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Run the server-side structural validator (never trust the client-side validation
    ///    alone) - reject on any blocking issue.
    /// 2. Compute a content hash of the graph document; if it matches the current draft's hash,
    ///    no-op and return the existing version.
    /// 3. Insert a new WorkflowVersions row with Status = Draft.
    /// 4. Return the new version identifier.
    /// </remarks>
    Task<WorkflowVersionId> SaveDraftAsync(WorkflowId workflowId, WorkflowGraphDocument graph, UserId author);
}
