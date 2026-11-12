// File: IProjectAccessResolver.cs
// Answers "which projects may this caller manage LLM keys for and see usage of". The platform's personas are
// tenant-wide (tenancy.TenantUserRoles), and project membership (projects.ProjectMembers) names a persona per
// project, so a Project Owner is limited here, in code, to the projects where they are a member with the
// "Project Owner" persona (migration 0037 grants llm.settings.manage and usage.view to the Admin and Project
// Owner personas tenant-wide; this resolver provides the per-project limit). A tenant administrator (a caller
// holding personas.manage, which only the Admin persona has) is not limited.
//
// Ids are always the validated token's tenant and user, never request parameters.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Resolves the projects a caller may administer.</summary>
public interface IProjectAccessResolver
{
    /// <summary>Whether the caller is a tenant administrator (not limited to particular projects).</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="userId">The caller from the validated token.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True for a tenant administrator.</returns>
    Task<bool> IsTenantAdministratorAsync(Guid tenantId, Guid userId, CancellationToken ct);

    /// <summary>Lists the projects the caller owns through project membership.</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="userId">The caller from the validated token.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The ids of the tenant's projects where the caller is a member with the Project Owner persona.</returns>
    Task<IReadOnlyCollection<Guid>> ListOwnedProjectIdsAsync(Guid tenantId, Guid userId, CancellationToken ct);

    /// <summary>Whether the caller may administer one project: a tenant administrator, or an owner of that project.</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="userId">The caller from the validated token.</param>
    /// <param name="projectId">The project (already confirmed to belong to the tenant).</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when allowed.</returns>
    Task<bool> CanAdministerProjectAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken ct);
}
