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
}
