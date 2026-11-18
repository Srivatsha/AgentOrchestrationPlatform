// File: IPrincipalPermissionChecker.cs
// The principal-aware entry point beside the section 18 IPermissionChecker (whose user signature is unchanged):
// one question, "may this caller do this?", answered from the right source for each principal kind. Users are
// answered from database personas (through IPermissionChecker); services from tenancy.ServiceAccountPermissions.
// There is no cross-over: a user is never looked up in the service permission set, a service never in personas.

namespace AgentPlatform.IdentityAccess.Application.Interfaces;

using AgentPlatform.IdentityAccess.Application.Models;

/// <summary>Answers permission questions for either principal kind.</summary>
public interface IPrincipalPermissionChecker
{
    /// <summary>Whether <paramref name="principal"/> holds <paramref name="permissionCode"/>.</summary>
    /// <param name="principal">The resolved caller.</param>
    /// <param name="permissionCode">A user permission code (users) or a <c>svc.*</c> service code (services).</param>
    /// <returns>True only when granted. Never throws: unknown, inactive, null or failing lookups all return false.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A null principal or blank code is false.
    /// 2. User: ask IPermissionChecker (personas) for (tenant, user, code).
    /// 3. Service: true only when the account is active and holds the code in tenancy.ServiceAccountPermissions.
    /// 4. Any failure while asking is logged and answered false (fail closed).
    /// </remarks>
    Task<bool> HasPermissionAsync(CallerPrincipal principal, string permissionCode);
}
