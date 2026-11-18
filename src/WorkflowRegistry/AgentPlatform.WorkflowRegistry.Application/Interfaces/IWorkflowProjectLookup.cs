// File: IWorkflowProjectLookup.cs
// Resolves "which project does this workflow (or workflow version) belong to" so the Registry API can apply
// the project-membership rule (owner decision 2026-11-12) before any workflow route touches the resource.
// Reads go through the same tenant-filtered, not-deleted workflow definitions every other Registry read uses,
// so a missing, deleted and other-tenant workflow are the same outcome (Exists false).

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

/// <summary>The project a workflow belongs to, or that it does not exist for the caller's tenant.</summary>
/// <param name="Exists">False for a missing, deleted or other-tenant workflow or version.</param>
/// <param name="ProjectId">The workflow's project; null when it has none ("no project").</param>
public sealed record WorkflowProjectRef(bool Exists, Guid? ProjectId);

/// <summary>Resolves the owning project of a workflow, or of the workflow a version belongs to.</summary>
public interface IWorkflowProjectLookup
{
    /// <summary>Resolves the project of a workflow.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The lookup result for the ambient tenant.</returns>
    Task<WorkflowProjectRef> OfWorkflowAsync(WorkflowId workflowId, CancellationToken ct);

    /// <summary>Resolves the project of the workflow a version belongs to.</summary>
    /// <param name="versionId">The version.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The lookup result for the ambient tenant.</returns>
    Task<WorkflowProjectRef> OfVersionAsync(WorkflowVersionId versionId, CancellationToken ct);
}
