// File: IWorkflowVersionCatalog.cs
// Read side (plus restore) of version history, added so Studio can list, view, compare and restore
// versions and see the live-per-environment picture. Separate from IWorkflowDefinitionStore
// (whose signature is fixed by the component spec) and from IPromotionService (writes only), per
// ISP: the history panel needs neither the save path's validator nor the approval path's policy.

using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>Version history, head lookup, restore and promotion overview for one workflow.</summary>
public interface IWorkflowVersionCatalog
{
    /// <summary>Lists every version of a workflow, newest first.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">The workflow is not visible to the tenant.</exception>
    Task<IReadOnlyList<WorkflowVersionSummary>> ListVersionsAsync(WorkflowId workflowId);

    /// <summary>Fetches one version with its graph.</summary>
    /// <param name="workflowId">The workflow the version must belong to.</param>
    /// <param name="versionId">The version.</param>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">The workflow is not visible to the tenant.</exception>
    /// <exception cref="Domain.Exceptions.WorkflowVersionNotFoundException">No such version in that workflow.</exception>
    Task<WorkflowVersionDetail> GetVersionAsync(WorkflowId workflowId, WorkflowVersionId versionId);

    /// <summary>Fetches the newest version of any status, or null if none was ever saved.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">The workflow is not visible to the tenant.</exception>
    Task<WorkflowVersionDetail?> GetHeadAsync(WorkflowId workflowId);

    /// <summary>
    /// Saves an old version's graph as a NEW draft version (never mutating the old one) and
    /// returns the resulting head. If the old graph is already identical to the head, no new
    /// version is created and the head is returned.
    /// </summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="versionId">The version whose graph to copy.</param>
    /// <param name="author">The restoring user (from claims).</param>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">The workflow is not visible to the tenant.</exception>
    /// <exception cref="Domain.Exceptions.WorkflowVersionNotFoundException">No such version in that workflow.</exception>
    Task<WorkflowVersionDetail> RestoreVersionAsync(WorkflowId workflowId, WorkflowVersionId versionId, UserId author);

    /// <summary>Reads live-per-environment pointers, maker-checker policy and recent promotion history.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">The workflow is not visible to the tenant.</exception>
    Task<PromotionOverview> GetPromotionOverviewAsync(WorkflowId workflowId);

    /// <summary>Reports whether a version could be promoted and which credential scopes that would grant, using the same check promotion enforces.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="versionId">The version, which must belong to <paramref name="workflowId"/>.</param>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">The workflow is not visible to the tenant.</exception>
    /// <exception cref="Domain.Exceptions.WorkflowVersionNotFoundException">The version is not part of this workflow.</exception>
    Task<PromotionCheck> GetPromotionCheckAsync(WorkflowId workflowId, WorkflowVersionId versionId);
}
