// File: ProjectAuthorizationException.cs
// Thrown by ProjectMembershipService when the caller does not hold the "projects.manage"
// permission in the target project's tenant - component-technical-specification.md §15's Security
// checklist: "IProjectMembershipService writes require the caller to hold projects.manage (§18)
// in the target project's tenant, re-checked server-side on every call." Deliberately thrown
// BEFORE any existence check on the target ProjectId runs (see ProjectMembershipService.cs's
// header), so an unauthorized caller learns nothing about whether a given ProjectId even exists.

namespace AgentPlatform.ProjectsService.Domain.Exceptions;

/// <summary>Thrown when a caller lacking the <c>projects.manage</c> permission attempts a
/// membership-management write.</summary>
public sealed class ProjectAuthorizationException : Exception
{
    /// <summary>The tenant the permission check was evaluated against.</summary>
    public Guid TenantId { get; }

    /// <summary>The caller who was denied.</summary>
    public Guid UserId { get; }

    /// <summary>Creates the exception for the given denied caller.</summary>
    /// <param name="tenantId">The tenant the permission check was evaluated against.</param>
    /// <param name="userId">The caller who was denied.</param>
    public ProjectAuthorizationException(Guid tenantId, Guid userId)
        : base($"User '{userId}' does not hold 'projects.manage' in tenant '{tenantId}'.")
    {
        TenantId = tenantId;
        UserId = userId;
    }
}
