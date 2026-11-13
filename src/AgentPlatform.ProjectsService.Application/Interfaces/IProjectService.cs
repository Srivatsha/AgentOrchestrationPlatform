// File: IProjectService.cs
// The literal public contract from component-technical-specification.md §15's "Core contracts"
// block. Neither method takes an explicit tenant/caller parameter - see ProjectService.cs's file
// header for why that is read as "ambient context, exactly like ITenantContextAccessor," not a gap
// this chunk silently papered over.

namespace AgentPlatform.ProjectsService.Application.Interfaces;

/// <summary>Project lifecycle management — Console's project-management module only.</summary>
public interface IProjectService
{
    Task<Guid> CreateAsync(string name, string? description);

    /// <remarks>Archiving is soft — ProjectId references on workflows/queues/assets are never
    /// cascaded or nulled; an archived project's resources stay queryable, just hidden from the
    /// default "active projects" list.</remarks>
    Task ArchiveAsync(Guid projectId);

    /// <summary>
    /// Added 2026-11-01 (Edit Project UX gap): renames a project and/or replaces its description
    /// in place. Previously there was no update path at any layer — only <see cref="CreateAsync"/>
    /// and <see cref="ArchiveAsync"/> existed — so a typo in a project's name could never be fixed
    /// without archiving and re-creating it.
    /// </summary>
    /// <param name="projectId">The project to update, resolved within the ambient tenant only.</param>
    /// <param name="name">The project's new display name; must not be null/blank.</param>
    /// <param name="description">The project's new optional description.</param>
    /// <exception cref="Domain.Exceptions.ProjectAuthorizationException">Thrown when the ambient
    /// caller does not hold <c>projects.manage</c> in their own ambient tenant - the exact same
    /// gate <see cref="CreateAsync"/> and <see cref="ArchiveAsync"/> already enforce.</exception>
    /// <exception cref="Domain.Exceptions.ProjectNotFoundException">Thrown when
    /// <paramref name="projectId"/> does not resolve to a project visible to the ambient tenant.</exception>
    /// <exception cref="Domain.Exceptions.ProjectNameAlreadyExistsException">Thrown when
    /// <paramref name="name"/> is already taken by a different project within the ambient tenant -
    /// the same real <c>UQ_Projects_Tenant_Name</c> constraint <see cref="CreateAsync"/> relies on
    /// is the actual backstop here too.</exception>
    Task UpdateAsync(Guid projectId, string name, string? description);

    /// <summary>
    /// Added by build-admin-users (spec section 15 amendment): reverses <see cref="ArchiveAsync"/>, returning an
    /// Archived project to Active. Idempotent: restoring an Active project is a no-op. Requires projects.manage
    /// AND administration of that project (tenant Admin or an owner of it), enforced here in the application layer.
    /// </summary>
    /// <param name="projectId">The project to restore, resolved within the ambient tenant only.</param>
    /// <exception cref="Domain.Exceptions.ProjectAuthorizationException">Caller lacks projects.manage, or is a member but not an owner/Admin.</exception>
    /// <exception cref="Domain.Exceptions.ProjectNotFoundException">Missing, foreign-tenant and not-a-member are indistinguishable.</exception>
    Task RestoreAsync(Guid projectId);
}
