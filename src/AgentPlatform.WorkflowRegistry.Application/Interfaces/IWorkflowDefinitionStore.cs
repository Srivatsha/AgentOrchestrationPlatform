// File: IWorkflowDefinitionStore.cs
// The literal contract from component-technical-specification.md §4's Core contracts block,
// unchanged in signature. Implemented in Infrastructure/Persistence/EfWorkflowDefinitionStore.cs
// against the real registry.WorkflowDefinitions/WorkflowVersions tables.

using AgentPlatform.WorkflowRegistry.Application.Models;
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
    /// Added 2026-10-30 (flat project scoping): creates a brand-new, empty workflow definition -
    /// previously there was no way to create one at all (SaveDraftAsync has always required the
    /// row to already exist, by design, and nothing else ever inserted one). This is what a
    /// Console "+ New workflow" action calls before Studio ever gets to author a graph for it.
    /// </summary>
    /// <param name="name">Display name, unique within the calling tenant.</param>
    /// <param name="description">Optional description.</param>
    /// <param name="projectId">The owning project, or null to leave ungrouped.</param>
    /// <param name="createdBy">The creating user.</param>
    /// <returns>The newly created workflow's identity.</returns>
    /// <exception cref="Domain.Exceptions.WorkflowNameAlreadyExistsException">Thrown when
    /// <paramref name="name"/> is already taken within the calling tenant.</exception>
    Task<WorkflowId> CreateAsync(string name, string? description, Guid? projectId, UserId createdBy);

    /// <summary>
    /// Added 2026-10-30 (flat project scoping): lists workflow definitions for the current tenant,
    /// optionally narrowed to one project - backs a Project's "Workflows" tab.
    /// </summary>
    /// <param name="projectId">When given, only workflows belonging to this project; when null,
    /// every workflow visible to the current tenant.</param>
    /// <returns>Matching workflows, newest first.</returns>
    Task<IReadOnlyList<WorkflowSummary>> ListAsync(Guid? projectId);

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

    /// <summary>
    /// Added 2026-10-30 (Workflow Studio UX pass): reads back the current (latest, by
    /// VersionNumber) Draft-status graph for a workflow, if one exists. Previously there was no
    /// way at all to reopen a previously-saved draft for editing - SaveDraftAsync is write-only,
    /// and GetPromotedGraphAsync only ever returns a PROMOTED version. Studio needs this to make
    /// switching between workflows (its own Workflows resource panel) actually load each one's
    /// real saved state, rather than just swapping which id the next Publish targets.
    /// </summary>
    /// <param name="workflowId">The workflow to read.</param>
    /// <returns>The latest draft's graph document, or null if this workflow has never had a draft
    /// saved (a brand-new workflow, right after CreateAsync) - not an exception, since "nothing
    /// saved yet" is an ordinary, expected state for a freshly created workflow.</returns>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">Thrown when
    /// <paramref name="workflowId"/> does not resolve to a workflow visible to the current tenant.</exception>
    Task<WorkflowGraphDocument?> GetLatestDraftGraphAsync(WorkflowId workflowId);
}
