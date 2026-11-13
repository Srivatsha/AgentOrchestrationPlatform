// File: FakeProjectStore.cs
// In-memory IProjectStore test double - records every InsertAsync call and lets a test
// pre-program TryArchiveAsync's outcome, so ProjectServiceTests can assert ProjectService's own
// orchestration logic in isolation from EF Core.

namespace AgentPlatform.ProjectsService.Tests.Fakes;

using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.ProjectsService.Domain.Entities;

/// <summary>In-memory <see cref="IProjectStore"/> double for Application-layer unit tests.</summary>
public sealed class FakeProjectStore : IProjectStore
{
    /// <summary>Every <see cref="Project"/> passed to <see cref="InsertAsync"/>, in call order.</summary>
    public List<Project> Inserted { get; } = new();

    /// <summary>The outcome <see cref="TryArchiveAsync"/> returns on its next call.</summary>
    public ProjectArchiveOutcome ArchiveOutcomeToReturn { get; set; } = ProjectArchiveOutcome.Archived;

    /// <summary>The ProjectId most recently passed to <see cref="TryArchiveAsync"/>, or null if never called.</summary>
    public Guid? LastArchiveRequestedProjectId { get; private set; }

    /// <summary>The outcome <see cref="UpdateAsync"/> returns on its next call.</summary>
    public ProjectUpdateOutcome UpdateOutcomeToReturn { get; set; } = ProjectUpdateOutcome.Updated;

    /// <summary>The (ProjectId, Name, Description) most recently passed to <see cref="UpdateAsync"/>, or null if never called.</summary>
    public (Guid ProjectId, string Name, string? Description)? LastUpdateRequest { get; private set; }

    /// <inheritdoc />
    public Task InsertAsync(Project project)
    {
        Inserted.Add(project);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<ProjectArchiveOutcome> TryArchiveAsync(Guid projectId)
    {
        LastArchiveRequestedProjectId = projectId;
        return Task.FromResult(ArchiveOutcomeToReturn);
    }

    /// <inheritdoc />
    public ProjectRestoreOutcome RestoreOutcomeToReturn { get; set; } = ProjectRestoreOutcome.Restored;

    /// <summary>Records the restore request and returns the scripted outcome.</summary>
    /// <param name="projectId">The project asked to restore.</param>
    public Task<ProjectRestoreOutcome> TryRestoreAsync(Guid projectId) => Task.FromResult(RestoreOutcomeToReturn);

    public Task<ProjectUpdateOutcome> UpdateAsync(Guid projectId, string name, string? description)
    {
        LastUpdateRequest = (projectId, name, description);
        return Task.FromResult(UpdateOutcomeToReturn);
    }
}
