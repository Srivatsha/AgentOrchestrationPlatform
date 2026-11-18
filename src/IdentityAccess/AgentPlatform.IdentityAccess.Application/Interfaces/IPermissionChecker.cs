// File: IPermissionChecker.cs
// THE CANONICAL DECLARATION of component-technical-specification.md §18's IPermissionChecker, line
// 1653's exact signature - this is the platform's single authorization seam. Every other service's
// *.Api project is expected to evaluate permission checks through this interface rather than its
// own ad hoc role list (this chunk's own Scope section). build-projects-service has already created
// a deliberate, documented, signature-identical LOCAL MIRROR of this exact interface at
// src/ProjectsService/AgentPlatform.ProjectsService.Application/Interfaces/IPermissionChecker.cs (authorized by
// component spec §18's "code against that interface's signature now" for a sibling, concurrently-
// built Tier 4 chunk) - that file must never be edited from here (it is that chunk's own declared
// scope), but this signature must stay byte-identical to it, since that mirror is coded against it.

namespace AgentPlatform.IdentityAccess.Application.Interfaces;

/// <summary>The hot-path check every other service's authorization filter depends on.</summary>
public interface IPermissionChecker
{
    /// <remarks>
    /// Steps:
    /// 1. Resolve the caller's assigned persona(s) for TenantId from
    ///    tenancy.TenantUserRoles.
    /// 2. Return true iff any assigned persona's RolePermissions include
    ///    the requested PermissionCode.
    /// 3. Never throws for an unknown user/code/tenant combination —
    ///    returns false, so a caller never needs a try/catch just to
    ///    gate a button or an endpoint.
    /// </remarks>
    Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode);
}
