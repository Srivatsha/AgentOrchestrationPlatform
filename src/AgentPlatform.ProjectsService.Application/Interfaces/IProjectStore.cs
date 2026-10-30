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
