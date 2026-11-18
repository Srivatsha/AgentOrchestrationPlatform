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

    /// <summary>One page of the project's members (build-console-pagination). The same existence and project-access checks as
    /// <see cref="ListMembersAsync"/> run first (a caller without access gets <c>ProjectNotFoundException</c> before any count), then the page is cut in the data query.</summary>
    /// <param name="projectId">The project.</param>
    /// <param name="page">The 1-based page.</param>
    /// <param name="pageSize">Rows per page (1 to 100).</param>
    /// <returns>The page and the total member count.</returns>
    Task<ProjectMemberPage> ListMembersPageAsync(Guid projectId, int page, int pageSize);
}
