// File: IProjectMemberStore.cs
// Persistence port for projects.ProjectMembers, composed by ProjectMembershipService. Like
// build-approvals-hitl's hitl.ApprovalTasks, projects.ProjectMembers carries no TenantId column of
// its own (data-model-specification.md §4.1); every method here that touches a specific
// ProjectId resolves it transitively through the ambient-tenant-filtered projects.Projects table
// first (see EfProjectMemberStore.cs's header) - the identical "resolve through the real,
// filtered parent" pattern build-workflow-registry proved for WorkflowVersions and
// build-approvals-hitl proved for ApprovalTasks/RunHistory.

namespace AgentPlatform.ProjectsService.Application.Interfaces;

using AgentPlatform.ProjectsService.Application.Models;

/// <summary>Write/read-side persistence for <c>projects.ProjectMembers</c>.</summary>
public interface IProjectMemberStore
{
    /// <summary>Whether <paramref name="projectId"/> resolves to a real project visible to the
    /// ambient tenant - the existence/isolation check every method below relies on being performed
    /// first by the calling service.</summary>
    /// <param name="projectId">The candidate project id.</param>
    Task<bool> ProjectExistsInTenantAsync(Guid projectId);

    /// <summary>
    /// Idempotently grants (or re-grants, updating the persona) membership - a single, atomic
    /// MERGE statement, never a read-then-decide-insert-or-update sequence, since
    /// <c>projects.ProjectMembers</c>'s primary key is <c>(ProjectId, UserId)</c> and a user may
    /// hold only one persona grant per project at a time.
    /// </summary>
    /// <param name="member">The membership grant to upsert.</param>
    /// <exception cref="AgentPlatform.ProjectsService.Domain.Exceptions.LastProjectOwnerException">The change would demote the project's last Project Owner. Checked inside one transaction that first locks the project row, so concurrent demotions cannot leave zero owners.</exception>
    Task UpsertAsync(ProjectMember member);

    /// <summary>
    /// Removes a membership grant via a single conditional DELETE. Idempotent: removing a user who
    /// is not (or no longer) a member is a benign no-op, not an error.
    /// </summary>
    /// <param name="projectId">The project to remove the member from.</param>
    /// <param name="userId">The member to remove.</param>
    /// <returns><see langword="true"/> if a row was actually deleted; <see langword="false"/> if
    /// no matching membership row existed.</returns>
    /// <exception cref="AgentPlatform.ProjectsService.Domain.Exceptions.LastProjectOwnerException">The user is the project's last Project Owner. Checked inside one transaction that first locks the project row, so concurrent removals cannot leave zero owners.</exception>
    Task<bool> RemoveAsync(Guid projectId, Guid userId);

    /// <summary>Lists every membership grant for a project.</summary>
    /// <param name="projectId">The project whose members to list.</param>
    Task<IReadOnlyList<ProjectMember>> ListAsync(Guid projectId);

    /// <summary>Lists ONE page of a project's membership grants (build-console-pagination), cut in the database query:
    /// count plus ORDER BY AddedAt, UserId with OFFSET/FETCH, display names read for that page's users only.</summary>
    /// <param name="projectId">The project whose members to list.</param>
    /// <param name="page">The 1-based page (already normalised).</param>
    /// <param name="pageSize">Rows per page (already normalised to 1..100).</param>
    /// <returns>The page and the project's total member count.</returns>
    Task<ProjectMemberPage> ListPageAsync(Guid projectId, int page, int pageSize);

    /// <summary>
    /// Whether the persona id is one a project member may carry (Project Owner, Author, Approver, Viewer or Operator, resolved by
    /// name). Admin and unknown ids are not assignable.
    /// </summary>
    /// <param name="personaRoleId">The persona (role) id.</param>
    /// <returns>True when assignable.</returns>
    Task<bool> IsAssignableMemberPersonaAsync(Guid personaRoleId);
}
