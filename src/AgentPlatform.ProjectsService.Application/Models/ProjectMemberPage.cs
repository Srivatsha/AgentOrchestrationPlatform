// File: ProjectMemberPage.cs
// One page of a project's members plus the total member count, returned by IProjectMemberStore.ListPageAsync and
// IProjectMembershipService.ListMembersPageAsync (build-console-pagination). The page is cut inside the database query.
// Plain DTO, no behavior.

namespace AgentPlatform.ProjectsService.Application.Models;

/// <summary>A page of <see cref="ProjectMember"/> rows with the project's total member count.</summary>
/// <param name="Items">The members of the requested page, oldest grant first.</param>
/// <param name="TotalCount">How many members the project has across all pages.</param>
public sealed record ProjectMemberPage(IReadOnlyList<ProjectMember> Items, int TotalCount);
