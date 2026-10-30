// File: IPersonaCatalog.cs
// The literal public contract from component-technical-specification.md §18's "Core contracts"
// block. See PersonaCatalog.cs's own header for why `tenantId` is accepted but not used to filter
// the result - the five personas and their granted permissions are a single, tenant-agnostic
// catalog by schema design (tenancy.Roles/Permissions/RolePermissions carry no TenantId column of
// their own; only tenancy.TenantUserRoles - the ASSIGNMENT - is tenant-scoped).

namespace AgentPlatform.IdentityAccess.Application.Interfaces;

using AgentPlatform.IdentityAccess.Application.Models;

/// <summary>Read-only catalog of personas and what each one grants. Console's Personas module.</summary>
public interface IPersonaCatalog
{
    Task<IReadOnlyList<Persona>> ListPersonasAsync(Guid tenantId);
}
