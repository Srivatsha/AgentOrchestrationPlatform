// File: WorkflowVersion.cs
// Domain aggregate for registry.WorkflowVersions - the immutable-once-promoted heart of this
// whole component. Its own EnsureGraphDocumentMutationAllowed method is the in-process,
// pre-database half of this chunk's Definition of Done ("this service must refuse the request
// itself, first"); Infrastructure/Persistence/WorkflowRegistryDbContext.cs's SaveChangesAsync
// override calls it on every tracked change before a single statement reaches SQL Server, ahead
// of - not instead of - the DB's own INSTEAD OF UPDATE trigger.

using AgentPlatform.WorkflowRegistry.Domain.Enums;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Domain.Entities;

/// <summary>
/// One versioned graph document belonging to a <see cref="WorkflowDefinition"/>. Immutable once
/// <see cref="Status"/> leaves <see cref="WorkflowVersionStatus.Draft"/> - see
/// <see cref="EnsureGraphDocumentMutationAllowed"/>.
/// </summary>
public sealed class WorkflowVersion
{
    /// <summary>The version's identity.</summary>
    public WorkflowVersionId WorkflowVersionId { get; }

    /// <summary>The workflow this is a version of.</summary>
    public WorkflowId WorkflowId { get; }

    /// <summary>The 1-based sequence number of this version within its workflow.</summary>
    public int VersionNumber { get; }

    /// <summary>The serialized graph document (JSON), exactly as persisted to
    /// <c>registry.WorkflowVersions.GraphDocument</c>.</summary>
    public string GraphDocumentJson { get; }

    /// <summary>The SHA-256 content hash of <see cref="GraphDocumentJson"/>.</summary>
    public ContentHash ContentHash { get; }

    /// <summary>The version's current lifecycle status.</summary>
    public WorkflowVersionStatus Status { get; }

    /// <summary>The user who authored (saved the draft for) this version.</summary>
    public UserId AuthorId { get; }

    /// <summary>When this version row was created, in UTC.</summary>
    public DateTime CreatedAtUtc { get; }

    /// <summary>
    /// Reconstructs a <see cref="WorkflowVersion"/> from already-validated persisted state.
    /// </summary>
    /// <param name="workflowVersionId">The version's identity.</param>
    /// <param name="workflowId">The owning workflow.</param>
    /// <param name="versionNumber">Must be positive.</param>
    /// <param name="graphDocumentJson">Non-empty serialized graph document.</param>
    /// <param name="contentHash">The precomputed content hash of <paramref name="graphDocumentJson"/>.</param>
    /// <param name="status">The version's current status.</param>
    /// <param name="authorId">The authoring user.</param>
    /// <param name="createdAtUtc">Creation timestamp, in UTC.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="versionNumber"/> is not
    /// positive or <paramref name="graphDocumentJson"/> is null/whitespace.</exception>
    public WorkflowVersion(
        WorkflowVersionId workflowVersionId,
        WorkflowId workflowId,
        int versionNumber,
        string graphDocumentJson,
        ContentHash contentHash,
        WorkflowVersionStatus status,
        UserId authorId,
        DateTime createdAtUtc)
    {
        if (versionNumber <= 0)
        {
            throw new ArgumentException("Version number must be positive.", nameof(versionNumber));
        }

        if (string.IsNullOrWhiteSpace(graphDocumentJson))
        {
            throw new ArgumentException("Graph document JSON must not be null or blank.", nameof(graphDocumentJson));
        }

        WorkflowVersionId = workflowVersionId;
        WorkflowId = workflowId;
        VersionNumber = versionNumber;
        GraphDocumentJson = graphDocumentJson;
        ContentHash = contentHash;
        Status = status;
        AuthorId = authorId;
        CreatedAtUtc = createdAtUtc;
    }

    /// <summary>
    /// Guards the one invariant this whole component exists to enforce: a version's
    /// <c>GraphDocument</c> may only be written while it is still <see cref="WorkflowVersionStatus.Draft"/>.
    /// </summary>
    /// <exception cref="PromotedVersionImmutableException">Thrown when this version's
    /// <see cref="Status"/> is not <see cref="WorkflowVersionStatus.Draft"/>.</exception>
    /// <remarks>
    /// Steps:
    /// 1. If Status is Draft, allow the mutation - nothing further to check.
    /// 2. Otherwise, throw before the caller's change is ever handed to EF Core's change
    ///    tracker for a save, so the guard is enforced in application memory, not merely by
    ///    catching a database error after the fact.
    /// </remarks>
    public void EnsureGraphDocumentMutationAllowed()
    {
        if (Status != WorkflowVersionStatus.Draft)
        {
            throw new PromotedVersionImmutableException(WorkflowVersionId, Status);
        }
    }

    /// <summary>
    /// Compares this version's <see cref="ContentHash"/> against a freshly computed one, for
    /// <c>IWorkflowDefinitionStore.SaveDraftAsync</c>'s no-op check.
    /// </summary>
    /// <param name="candidateHash">The content hash of the graph document a caller wants to save.</param>
    /// <returns><c>true</c> when the content is identical to what this version already stores.</returns>
    public bool HasSameContentAs(ContentHash candidateHash) => ContentHash.Equals(candidateHash);
}
