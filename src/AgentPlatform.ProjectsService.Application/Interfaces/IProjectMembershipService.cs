// File: IProjectMembershipService.cs
// The literal public contract from component-technical-specification.md §15's "Core contracts"
// block. See ProjectMembershipService.cs's file header for how the projects.manage authorization
// check (§15's Security checklist) is enforced against a caller identity that, like IProjectService
// above, is not an explicit parameter of this fixed signature.

namespace AgentPlatform.ProjectsService.Application.Interfaces;

using AgentPlatform.ProjectsService.Application.Models;

/// <summary>Project membership, scoped by persona (see §18) rather than a project-local role.</summary>
public interface IProjectMembershipService
{
    Task AddMemberAsync(Guid projectId, Guid userId, Guid personaRoleId);

    Task RemoveMemberAsync(Guid projectId, Guid userId);

    Task<IReadOnlyList<ProjectMember>> ListMembersAsync(Guid projectId);
}
