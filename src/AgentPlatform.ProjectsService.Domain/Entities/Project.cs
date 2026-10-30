// File: Project.cs
// Domain aggregate root for projects.Projects. The real, atomic Active -> Archived transition is
// authoritatively enforced at the database level by EfProjectStore.TryArchiveAsync's conditional
// UPDATE ("WHERE StatusId = Active"), never by loading this object, mutating it, and calling
// SaveChanges - the same discipline build-approvals-hitl's ApprovalTask.cs already established for
// its own Pending -> Resolved transition. MarkArchived() below exists only so the state-transition
// rule itself (archiving is one-way; there is no un-archive) has one place it is expressed and
// unit-testable in isolation from EF Core - it is used by read-side mapping and by tests, never as
// the mechanism ArchiveAsync's correctness depends on.

namespace AgentPlatform.ProjectsService.Domain.Entities;

using AgentPlatform.ProjectsService.Domain.Enums;
using AgentPlatform.ProjectsService.Domain.ValueObjects;

/// <summary>
/// A grouping context ("Folder," per component-technical-specification.md §15) that workflows,
/// runs, queues, and assets optionally scope to.
/// </summary>
public sealed class Project
{
    /// <summary>This project's identity.</summary>
    public ProjectId ProjectId { get; }

    /// <summary>The owning tenant. A raw <see cref="Guid"/>, not
    /// <c>AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId</c> - Domain carries zero
    /// ProjectReferences, per the Project structure convention; the typed value object is applied
    /// only at the Infrastructure persistence-record layer (see ProjectRecord.cs).</summary>
    public Guid TenantId { get; }

    /// <summary>The project's display name. Unique per tenant (<c>UQ_Projects_Tenant_Name</c>).</summary>
    public string Name { get; }

    /// <summary>An optional free-text description.</summary>
    public string? Description { get; }

    /// <summary>The current lifecycle state.</summary>
    public ProjectStatus Status { get; private set; }

    /// <summary>The user who created this project.</summary>
    public Guid CreatedBy { get; }

    /// <summary>When this project was created.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>
    /// Reconstructs a <see cref="Project"/> from already-persisted state (used when mapping a row
    /// read back from <c>projects.Projects</c>), or constructs a brand-new Active project (used by
    /// <see cref="Project.Create"/>).
    /// </summary>
    /// <param name="projectId">This project's identity.</param>
    /// <param name="tenantId">The owning tenant; must not be <see cref="Guid.Empty"/>.</param>
    /// <param name="name">The project's display name; must not be null/blank.</param>
    /// <param name="description">An optional free-text description.</param>
    /// <param name="status">The current lifecycle state.</param>
    /// <param name="createdBy">The creating user; must not be <see cref="Guid.Empty"/>.</param>
    /// <param name="createdAt">Creation timestamp.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="tenantId"/> or
    /// <paramref name="createdBy"/> is <see cref="Guid.Empty"/>, or <paramref name="name"/> is
    /// null/blank.</exception>
    public Project(
        ProjectId projectId,
        Guid tenantId,
        string name,
        string? description,
        ProjectStatus status,
        Guid createdBy,
        DateTimeOffset createdAt)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A project must belong to a real tenant.", nameof(tenantId));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A project must have a non-blank name.", nameof(name));
        }

        if (createdBy == Guid.Empty)
        {
            throw new ArgumentException("A project must record a real creating user.", nameof(createdBy));
        }

        ProjectId = projectId;
        TenantId = tenantId;
        Name = name;
        Description = description;
        Status = status;
        CreatedBy = createdBy;
        CreatedAt = createdAt;
    }

    /// <summary>
    /// Creates a brand-new, Active project with a freshly generated identity.
    /// </summary>
    /// <param name="tenantId">The owning tenant.</param>
    /// <param name="name">The project's display name.</param>
    /// <param name="description">An optional free-text description.</param>
    /// <param name="createdBy">The creating user.</param>
    /// <param name="now">The current time (injected, never <see cref="DateTimeOffset.UtcNow"/> directly, for deterministic tests).</param>
    public static Project Create(Guid tenantId, string name, string? description, Guid createdBy, DateTimeOffset now) =>
        new(ProjectId.New(), tenantId, name, description, ProjectStatus.Active, createdBy, now);

    /// <summary>
    /// Applies the Active -> Archived transition to this in-memory representation. Used for
    /// read-side projections and tests only - never the mechanism that enforces the real,
    /// conditional-UPDATE-backed transition; see this file's header.
    /// </summary>
    public void MarkArchived() => Status = ProjectStatus.Archived;
}
