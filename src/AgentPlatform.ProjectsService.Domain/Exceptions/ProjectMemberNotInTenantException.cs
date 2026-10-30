// File: ProjectMemberNotInTenantException.cs
// Translates a foreign-key violation on projects.ProjectMembers' FK_ProjectMembers_TenantUser
// (data-model-specification.md §4.1, escalation E2) into a clean domain exception, raised by
// EfProjectMemberStore.UpsertAsync when the target UserId has no tenancy.TenantUsers row for the
// ambient tenant - a real user who simply does not belong to this tenant, distinct from a UserId
// that does not exist at all (tenancy.Users' own FK would reject that one instead). The real
// database constraint remains the actual backstop; this exception only makes the resulting
// failure legible instead of a raw SqlException/DbUpdateException.

namespace AgentPlatform.ProjectsService.Domain.Exceptions;

/// <summary>Thrown when granting project membership to a user who is not a member of the project's tenant.</summary>
public sealed class ProjectMemberNotInTenantException : Exception
{
    /// <summary>The project the membership grant targeted.</summary>
    public Guid ProjectId { get; }

    /// <summary>The user who does not belong to <see cref="TenantId"/>.</summary>
    public Guid UserId { get; }

    /// <summary>The tenant the user does not belong to.</summary>
    public Guid TenantId { get; }

    /// <summary>Creates the exception for the given membership-grant rejection.</summary>
    /// <param name="projectId">The project the membership grant targeted.</param>
    /// <param name="userId">The user who does not belong to <paramref name="tenantId"/>.</param>
    /// <param name="tenantId">The tenant the user does not belong to.</param>
    /// <param name="innerException">The underlying constraint-violation exception, for diagnostics.</param>
    public ProjectMemberNotInTenantException(Guid projectId, Guid userId, Guid tenantId, Exception? innerException = null)
        : base($"User '{userId}' cannot be granted membership on project '{projectId}': the user does not belong to tenant '{tenantId}'.", innerException)
    {
        ProjectId = projectId;
        UserId = userId;
        TenantId = tenantId;
    }
}
