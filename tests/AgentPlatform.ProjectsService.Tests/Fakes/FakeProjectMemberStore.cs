// File: FakeProjectMemberStore.cs
// In-memory IProjectMemberStore test double - lets ProjectMembershipServiceTests prove the
// authorization-then-existence check order and the no-mutation-on-denial guarantee without EF Core.

namespace AgentPlatform.ProjectsService.Tests.Fakes;

using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Models;

/// <summary>In-memory <see cref="IProjectMemberStore"/> double for Application-layer unit tests.</summary>
public sealed class FakeProjectMemberStore : IProjectMemberStore
{
    /// <summary>The value <see cref="ProjectExistsInTenantAsync"/> returns. Defaults to true.</summary>
    public bool ProjectExists { get; set; } = true;

    /// <summary>Every <see cref="ProjectMember"/> passed to <see cref="UpsertAsync"/>, in call order.</summary>
    public List<ProjectMember> Upserted { get; } = new();

    /// <summary>Every (ProjectId, UserId) pair passed to <see cref="RemoveAsync"/>, in call order.</summary>
    public List<(Guid ProjectId, Guid UserId)> RemovalAttempts { get; } = new();

    /// <summary>The value <see cref="RemoveAsync"/> returns. Defaults to true.</summary>
    public bool RemoveResultToReturn { get; set; } = true;

    /// <summary>The list <see cref="ListAsync"/> returns.</summary>
    public List<ProjectMember> MembersToReturn { get; set; } = new();

    /// <summary>The value <see cref="IsAssignableMemberPersonaAsync"/> returns. Defaults to true.</summary>
    public bool PersonaAssignable { get; set; } = true;

    /// <inheritdoc />
    public Task<bool> IsAssignableMemberPersonaAsync(Guid personaRoleId) => Task.FromResult(PersonaAssignable);

    /// <inheritdoc />
    public Task<bool> ProjectExistsInTenantAsync(Guid projectId) => Task.FromResult(ProjectExists);

    /// <inheritdoc />
    public Task UpsertAsync(ProjectMember member)
    {
        Upserted.Add(member);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> RemoveAsync(Guid projectId, Guid userId)
    {
        RemovalAttempts.Add((projectId, userId));
        return Task.FromResult(RemoveResultToReturn);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ProjectMember>> ListAsync(Guid projectId)
    {
        FullListCalls++;
        return Task.FromResult<IReadOnlyList<ProjectMember>>(MembersToReturn);
    }

    /// <summary>How many times the full-list <see cref="ListAsync"/> was called (the paged route must leave this at zero).</summary>
    public int FullListCalls { get; private set; }

    /// <summary>Every (page, pageSize) pair passed to <see cref="ListPageAsync"/>, in call order.</summary>
    public List<(int Page, int PageSize)> PageRequests { get; } = new();

    /// <inheritdoc />
    public Task<ProjectMemberPage> ListPageAsync(Guid projectId, int page, int pageSize)
    {
        PageRequests.Add((page, pageSize));
        var items = MembersToReturn.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return Task.FromResult(new ProjectMemberPage(items, MembersToReturn.Count));
    }
}
