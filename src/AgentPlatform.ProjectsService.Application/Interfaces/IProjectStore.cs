// File: IProjectStore.cs
// Persistence port for projects.Projects, composed by ProjectService (the concrete IProjectService)
// - segregated from IProjectReader (ISP: the read seam every OTHER service depends on is never
// coupled to this component's own write-path persistence details) and from IProjectMemberStore
// (SRP: project lifecycle vs. project membership are two different jobs, per §15's own SRP note).

namespace AgentPlatform.ProjectsService.Application.Interfaces;

using AgentPlatform.ProjectsService.Domain.Entities;

/// <summary>Write-side persistence for <c>projects.Projects</c>.</summary>
public interface IProjectStore
{
    /// <summary>Inserts a brand-new project row.</summary>
    /// <remarks>Added by build-admin-users: in the SAME transaction the creator (project.CreatedBy) becomes a member carrying the Project Owner persona.</remarks>
    /// <remarks>Added by build-admin-users: in the SAME transaction the creator (project.CreatedBy) becomes a member carrying the Project Owner persona.</remarks>
    /// <param name="project">The project to persist.</param>
    /// <exception cref="Domain.Exceptions.ProjectNameAlreadyExistsException">Thrown when the
    /// insert violates <c>UQ_Projects_Tenant_Name</c>.</exception>
    Task InsertAsync(Project project);

    /// <summary>
    /// Attempts the one-way Active -&gt; Archived transition via a single, atomic conditional
    /// UPDATE (<c>WHERE StatusId = Active</c>) - never a load-then-SaveChanges sequence, per
    /// component-technical-specification.md §5 and data-engineer-agent.md's "Atomic transactions"
    /// section.
    /// </summary>
    /// <param name="projectId">The project to archive, resolved within the ambient tenant only.</param>
    /// <returns>The outcome: whether this call performed the transition, found it already
    /// performed, or found no such project in the caller's tenant.</returns>
    Task<ProjectArchiveOutcome> TryArchiveAsync(Guid projectId);

    /// <summary>
    /// Added 2026-11-01 (Edit Project UX gap): updates a project's own Name/Description in place.
    /// Unlike <see cref="TryArchiveAsync"/>, this is not a one-way state transition guarded by a
    /// conditional UPDATE's own atomicity - it is a plain field update, so the real
    /// <c>UQ_Projects_Tenant_Name</c> constraint (never a check-then-update race) is the only thing
    /// that needs to be atomic here, exactly like <see cref="InsertAsync"/>'s own precedent.
    /// </summary>
    /// <param name="projectId">The project to update, resolved within the ambient tenant only.</param>
    /// <param name="name">The new display name.</param>
    /// <param name="description">The new optional description.</param>
    /// <returns>Whether a row was actually updated, or no such project is visible to the caller's
    /// tenant.</returns>
    /// <exception cref="Domain.Exceptions.ProjectNameAlreadyExistsException">Thrown when the update
    /// violates <c>UQ_Projects_Tenant_Name</c>.</exception>
    Task<ProjectUpdateOutcome> UpdateAsync(Guid projectId, string name, string? description);

    /// <summary>
    /// Added by build-admin-users: the Archived -&gt; Active transition as one atomic conditional UPDATE.
    /// </summary>
    /// <param name="projectId">The project to restore, resolved within the ambient tenant only.</param>
    /// <returns>Restored, AlreadyActive (idempotent success) or NotFound.</returns>
    Task<ProjectRestoreOutcome> TryRestoreAsync(Guid projectId);
}

/// <summary>The outcomes of <see cref="IProjectStore.TryRestoreAsync"/>.</summary>
public enum ProjectRestoreOutcome
{
    /// <summary>This call performed the Archived -&gt; Active transition.</summary>
    Restored,

    /// <summary>The project was already Active; restoring is idempotent.</summary>
    AlreadyActive,

    /// <summary>No such project is visible to the caller tenant.</summary>
    NotFound,
}

/// <summary>The two possible outcomes of <see cref="IProjectStore.UpdateAsync"/>.</summary>
public enum ProjectUpdateOutcome
{
    /// <summary>This call updated the project's row.</summary>
    Updated,

    /// <summary>No such project is visible to the caller's tenant - either it genuinely does not
    /// exist, or it belongs to a different tenant; the two are indistinguishable by design,
    /// matching <see cref="ProjectArchiveOutcome.NotFound"/>'s identical framing.</summary>
    NotFound,
}

/// <summary>The three possible outcomes of <see cref="IProjectStore.TryArchiveAsync"/>.</summary>
public enum ProjectArchiveOutcome
{
    /// <summary>This call performed the Active -&gt; Archived transition.</summary>
    Archived,

    /// <summary>The project was already Archived in the caller's tenant - archiving is idempotent,
    /// so this is treated as success, not an error.</summary>
    AlreadyArchived,

    /// <summary>No such project is visible to the caller's tenant - either it genuinely does not
    /// exist, or it belongs to a different tenant; the two are indistinguishable by design.</summary>
    NotFound,
}
