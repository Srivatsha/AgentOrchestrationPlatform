// File: WorkflowDefinition.cs
// Domain aggregate root for registry.WorkflowDefinitions - the named, tenant-owned workflow a
// series of WorkflowVersions belongs to.
//
// TenantId is carried here as a raw, pre-validated Guid rather than
// AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId, even though this row is exactly the
// one place in this component's schema that IS tenant-scoped and the chunk's own briefing
// requires using the real Multi-Tenancy library "as a real project dependency, not a
// reimplementation." The two are not in tension: the Project structure convention fixes Domain
// at zero ProjectReferences (including to another component's Domain project), so the *type*
// AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId cannot appear here without violating
// that rule. The real library is instead wired in at the Infrastructure boundary, where it
// belongs: Infrastructure/Persistence/Records/WorkflowDefinitionRecord.cs is the actual
// IHasTenant-implementing, EF-mapped type MultiTenancy's ApplyTenantFilters walks the model for,
// carrying a genuine MultiTenancy.Domain.ValueObjects.TenantId; it maps to/from this Domain
// entity's plain Guid at the repository boundary. This is a real, if awkward, seam in the
// library's public interface for a Domain-purity-observing consumer - flagged in this chunk's
// completion report per the briefing's own instruction, not silently worked around by
// re-implementing tenant resolution.

namespace AgentPlatform.WorkflowRegistry.Domain.Entities;

/// <summary>
/// A named, tenant-owned workflow. The unit a series of <see cref="WorkflowVersion"/> rows
/// belongs to.
/// </summary>
public sealed class WorkflowDefinition
{
    /// <summary>The workflow's identity.</summary>
    public ValueObjects.WorkflowId WorkflowId { get; }

    /// <summary>The owning tenant's <c>tenancy.Tenants.TenantId</c> - see this file's header for
    /// why this is a raw <see cref="Guid"/> rather than the Multi-Tenancy library's own value type.</summary>
    public Guid TenantId { get; }

    /// <summary>The workflow's display name, unique within its tenant.</summary>
    public string Name { get; }

    /// <summary>An optional human-readable description.</summary>
    public string? Description { get; }

    /// <summary>The owning <c>projects.Projects.ProjectId</c>, or null for a workflow not grouped
    /// under any project. Added 2026-10-30 (flat project scoping) - mirrors the already-migrated
    /// nullable <c>registry.WorkflowDefinitions.ProjectId</c> column (0014_Projects_SchemaAndTables.sql),
    /// which existed in the schema but was never read or written anywhere in this component until
    /// now. A raw <see cref="Guid"/>, not a Projects-service value type, for the same Domain-purity
    /// reason <see cref="TenantId"/> is a raw Guid here - see this file's own header.</summary>
    public Guid? ProjectId { get; }

    /// <summary>The user who created this workflow definition.</summary>
    public ValueObjects.UserId CreatedBy { get; }

    /// <summary>When this workflow definition was created, in UTC.</summary>
    public DateTime CreatedAtUtc { get; }

    /// <summary>
    /// Reconstructs a <see cref="WorkflowDefinition"/> from already-validated persisted state.
    /// </summary>
    /// <param name="workflowId">The workflow's identity.</param>
    /// <param name="tenantId">The owning tenant's raw GUID.</param>
    /// <param name="name">Non-empty display name.</param>
    /// <param name="description">Optional description.</param>
    /// <param name="projectId">The owning project's raw GUID, or null if ungrouped.</param>
    /// <param name="createdBy">The creating user.</param>
    /// <param name="createdAtUtc">Creation timestamp, in UTC.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="name"/> is null/whitespace
    /// or <paramref name="tenantId"/> is <see cref="Guid.Empty"/>.</exception>
    public WorkflowDefinition(
        ValueObjects.WorkflowId workflowId,
        Guid tenantId,
        string name,
        string? description,
        Guid? projectId,
        ValueObjects.UserId createdBy,
        DateTime createdAtUtc)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A workflow definition must belong to a real tenant.", nameof(tenantId));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Workflow name must not be null or blank.", nameof(name));
        }

        WorkflowId = workflowId;
        TenantId = tenantId;
        Name = name;
        Description = description;
        ProjectId = projectId;
        CreatedBy = createdBy;
        CreatedAtUtc = createdAtUtc;
    }
}
