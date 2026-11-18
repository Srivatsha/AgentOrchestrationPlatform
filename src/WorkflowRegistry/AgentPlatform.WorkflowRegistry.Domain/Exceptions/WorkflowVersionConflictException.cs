// File: WorkflowVersionConflictException.cs
// Optimistic-concurrency signal for SaveDraftAsync. Versions are immutable and append-only, so two
// editors can never corrupt a row - but without a check, the second editor's save would silently
// become the newest version and the first editor's work would vanish from "latest" without either
// person noticing. The caller states which version it was editing from (its base); if the head has
// moved on since, the save is refused and this exception tells the caller where the head is now.

namespace AgentPlatform.WorkflowRegistry.Domain.Exceptions;

/// <summary>Thrown when a draft save names a base version that is no longer the workflow's newest.</summary>
public sealed class WorkflowVersionConflictException : Exception
{
    /// <summary>The id of the workflow's current newest version.</summary>
    public Guid CurrentHeadVersionId { get; }

    /// <summary>The current newest version's 1-based number, for display.</summary>
    public int CurrentHeadVersionNumber { get; }

    /// <summary>Creates the exception.</summary>
    /// <param name="workflowId">The workflow being saved to.</param>
    /// <param name="currentHeadVersionId">The newest version's id at the time of the check.</param>
    /// <param name="currentHeadVersionNumber">The newest version's number.</param>
    public WorkflowVersionConflictException(ValueObjects.WorkflowId workflowId, Guid currentHeadVersionId, int currentHeadVersionNumber)
        : base($"Workflow '{workflowId}' has a newer version (v{currentHeadVersionNumber}) than the one these changes were based on.")
    {
        CurrentHeadVersionId = currentHeadVersionId;
        CurrentHeadVersionNumber = currentHeadVersionNumber;
    }
}
