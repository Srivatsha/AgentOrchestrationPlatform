// File: IPermissionChecker.cs
// LOCAL, BYTE-IDENTICAL-SIGNATURE DECLARATION OF A SIBLING CHUNK'S CONTRACT - a deliberate,
// documented integration seam, not a silent reinvention. This is the exact shape of
// component-technical-specification.md §18's IPermissionChecker (component spec line 1653),
// canonically owned by build-identity-access-service (Tier 4, built by a separate, concurrent
// agent invocation). This chunk's own dispatch brief explicitly authorizes this: "declare your own
// Application-layer port with §18's exact signature ... gated on the permission code
// assets.manage. Do not take a ProjectReference on the Identity & Access service's assembly."
//
// Why a local copy instead of a ProjectReference: the two chunks are being built by separate,
// concurrent specialist invocations with no shared contracts project to reference, and
// team-member.md forbids touching another chunk's declared scope. No concrete implementation of
// this interface ships from this project - AssetsServiceCollectionExtensions.cs requires the HOST
// composition root to supply the real one. Same precedent build-projects-service's own
// IPermissionChecker.cs already established for the identical gap.
//
// FLAGGED FOR THE ARCHITECT/MANAGER AT POST-COMPLETION: once build-identity-access-service ships
// its own canonical IPermissionChecker, this local declaration should be deleted and every
// reference here repointed at that chunk's real Application project - the two are structurally
// identical. Until then, this is the only way to satisfy "code against the interface's signature
// now; don't block" with two chunks built in parallel by different agents.

namespace AgentPlatform.AssetsService.Application.Interfaces;

/// <summary>The hot-path check every other service's authorization filter depends on. See this
/// file's header for why this is a local mirror of build-identity-access-service's canonical
/// interface rather than a direct reference to it.</summary>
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
