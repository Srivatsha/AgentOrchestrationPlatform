// File: IProjectAccessPolicy.cs
// THE single project-access seam (owner decision 2026-11-12): a user may view, run, author or chat in a
// project only when they are a member of it (projects.ProjectMembers) or a tenant Admin. Personas stay
// tenant-wide and decide WHAT a member may do (IPermissionChecker, the database is the only authority);
// this policy decides WHICH projects. Both the Web API Gateway and the Workflow Registry API consume it,
// and exactly one implementation (SqlProjectAccessPolicy) holds the membership SQL.
//
// Tenant and user ids are always the validated token's, never request parameters. The implementation
// re-checks the tenant on every query so a foreign-tenant project id can never be granted.
//
// Spec amendment note: this interface is an addition to component-technical-specification.md section 15.

namespace AgentPlatform.ProjectsService.Application.Interfaces;

using AgentPlatform.ProjectsService.Application.Models;

/// <summary>Decides which projects a caller may access and administer.</summary>
public interface IProjectAccessPolicy
{
    /// <summary>Whether the caller is a tenant administrator (holds personas.manage; only the Admin persona does).</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="userId">The caller from the validated token.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True for a tenant administrator.</returns>
    Task<bool> IsTenantAdministratorAsync(Guid tenantId, Guid userId, CancellationToken ct);

    /// <summary>Resolves the projects the caller may access: everything for an Admin, otherwise the projects they are a member of.</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="userId">The caller from the validated token.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The access scope (unrestricted for an Admin).</returns>
    Task<ProjectAccessScope> GetAccessScopeAsync(Guid tenantId, Guid userId, CancellationToken ct);

    /// <summary>Whether the caller may access one project: an Admin (project must exist in the tenant) or a member.</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="userId">The caller from the validated token.</param>
    /// <param name="projectId">The project to check.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when allowed; false for missing, foreign-tenant and not-a-member alike.</returns>
    Task<bool> CanAccessProjectAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken ct);

    /// <summary>Lists the projects the caller owns: member rows carrying the Project Owner persona.</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="userId">The caller from the validated token.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The ids of the tenant's projects where the caller is a member with the Project Owner persona.</returns>
    Task<IReadOnlyCollection<Guid>> ListOwnedProjectIdsAsync(Guid tenantId, Guid userId, CancellationToken ct);

    /// <summary>Whether the caller may administer one project: a tenant administrator, or an owner of that project.</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="userId">The caller from the validated token.</param>
    /// <param name="projectId">The project to check.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when allowed.</returns>
    Task<bool> CanAdministerProjectAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken ct);
}
