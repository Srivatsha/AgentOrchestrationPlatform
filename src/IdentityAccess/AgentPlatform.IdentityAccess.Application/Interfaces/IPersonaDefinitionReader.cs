// File: IPersonaDefinitionReader.cs
// Internal read-only port (not part of component spec §18's public contract) over the tenant-
// agnostic persona CATALOG - tenancy.Roles/Permissions/RolePermissions, none of which carry a
// TenantId column (see PersonaCatalog.cs's header). Separated from IPersonaAssignmentStore (the
// tenant-scoped ASSIGNMENT writer) per this chunk's own SRP discussion in component spec §18: the
// catalog answers "what personas exist and what do they grant," the assignment store answers
// "which personas does this specific tenant's user hold."

namespace AgentPlatform.IdentityAccess.Application.Interfaces;

using AgentPlatform.IdentityAccess.Application.Models;

/// <summary>Read-only port over the persona catalog (<c>tenancy.Roles</c>/<c>Permissions</c>/
/// <c>RolePermissions</c>) and the hot-path permission-check query.</summary>
public interface IPersonaDefinitionReader
{
    /// <summary>Lists every persona (<c>tenancy.Roles</c> row) with its full granted-permission set.</summary>
    Task<IReadOnlyList<Persona>> ListAllPersonasAsync();

    /// <summary>Lists only the personas actually assigned to <paramref name="userId"/> within
    /// <paramref name="tenantId"/>, each with its full granted-permission set.</summary>
    Task<IReadOnlyList<Persona>> ListPersonasForUserAsync(Guid tenantId, Guid userId);

    /// <summary>The hot-path check: does any persona assigned to <paramref name="userId"/> within
    /// <paramref name="tenantId"/> grant <paramref name="permissionCode"/>? Never throws for an
    /// unknown tenant/user/code combination - a query with no matching rows simply returns
    /// <see langword="false"/>.</summary>
    Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode);
}
