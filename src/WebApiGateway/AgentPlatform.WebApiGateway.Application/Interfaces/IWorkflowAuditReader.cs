// File: IWorkflowAuditReader.cs
// Read-only "who changed what" view for a workflow, assembled from tables that ALREADY record the
// facts: registry.WorkflowDefinitions (creation), registry.WorkflowVersions (each saved version + AuthorId),
// registry.PromotionHistory (append-only promote/rollback + PerformedBy). No audit table is added and
// nothing is invented.
//
// NOT CAPTURED (so deliberately absent): renames and description edits (no history is kept, only the
// current Name), version status transitions (no actor/timestamp), canvas layout moves (UpdatedBy holds
// only the LAST editor), comments, and deletions.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>One audit event.</summary>
/// <param name="Kind">"WorkflowCreated", "VersionSaved", "Promoted" or "RolledBack".</param>
/// <param name="At">UTC time.</param>
/// <param name="ActorId">The user who did it.</param>
/// <param name="ActorName">Display name of the actor.</param>
/// <param name="Summary">Human readable one-liner built from the recorded facts.</param>
/// <param name="VersionNumber">Version involved, if any.</param>
/// <param name="Environment">Environment for promote/rollback.</param>
public sealed record WorkflowAuditEventDto(string Kind, DateTime At, Guid ActorId, string ActorName, string Summary, int? VersionNumber, string? Environment);

/// <summary>Reads a workflow's audit events, tenant-scoped.</summary>
public interface IWorkflowAuditReader
{
    /// <summary>Newest-first events (capped at 200 per source).</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="tenantId">The calling tenant.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <exception cref="Domain.Exceptions.StudioWorkflowNotFoundException">Workflow not visible to the tenant.</exception>
    Task<IReadOnlyList<WorkflowAuditEventDto>> ListAsync(Guid workflowId, Guid tenantId, CancellationToken ct);
}
