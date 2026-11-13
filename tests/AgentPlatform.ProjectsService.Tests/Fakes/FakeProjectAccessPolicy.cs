// File: FakeProjectAccessPolicy.cs
// Configurable in-memory IProjectAccessPolicy for ProjectsService unit tests. By default the caller is a tenant
// Admin (so pre-existing unit tests keep their meaning); tests flip IsAdmin and fill AccessibleIds/OwnedIds to
// exercise the member-but-not-owner and not-a-member paths. The real SQL implementation is exercised by the
// integration tests, not by this fake.

namespace AgentPlatform.ProjectsService.Tests.Fakes;

using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Models;

/// <summary>In-memory <see cref="IProjectAccessPolicy"/> for unit tests.</summary>
public sealed class FakeProjectAccessPolicy : IProjectAccessPolicy
{
    /// <summary>Whether the caller is a tenant Admin (default true).</summary>
    public bool IsAdmin { get; set; } = true;

    /// <summary>Projects the caller is a member of when not an Admin.</summary>
    public HashSet<Guid> AccessibleIds { get; } = new();

    /// <summary>Projects the caller owns when not an Admin.</summary>
    public HashSet<Guid> OwnedIds { get; } = new();

    /// <inheritdoc/>
    public Task<bool> IsTenantAdministratorAsync(Guid tenantId, Guid userId, CancellationToken ct) => Task.FromResult(IsAdmin);

    /// <inheritdoc/>
    public Task<ProjectAccessScope> GetAccessScopeAsync(Guid tenantId, Guid userId, CancellationToken ct) =>
        Task.FromResult(IsAdmin ? ProjectAccessScope.All() : ProjectAccessScope.Only(AccessibleIds));

    /// <inheritdoc/>
    public Task<bool> CanAccessProjectAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken ct) =>
        Task.FromResult(IsAdmin || AccessibleIds.Contains(projectId) || OwnedIds.Contains(projectId));

    /// <inheritdoc/>
    public Task<IReadOnlyCollection<Guid>> ListOwnedProjectIdsAsync(Guid tenantId, Guid userId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyCollection<Guid>>(OwnedIds.ToList());

    /// <inheritdoc/>
    public Task<bool> CanAdministerProjectAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken ct) =>
        Task.FromResult(IsAdmin || OwnedIds.Contains(projectId));
}
