// File: PermissionRequirement.cs
// The single authorization requirement every Gateway policy is built from: "the caller holds this
// permission code". Replaces the old role-claim policies (spec section 20): the JWT carries identity
// only, and PermissionAuthorizationHandler asks IPermissionChecker, which reads the database personas.

using Microsoft.AspNetCore.Authorization;

namespace AgentPlatform.WebApiGateway.Api.Auth;

/// <summary>Requires the caller to hold one permission code in the ambient tenant.</summary>
public sealed class PermissionRequirement : IAuthorizationRequirement
{
    /// <summary>Creates the requirement.</summary>
    /// <param name="permissionCode">A code from <see cref="PermissionCodes"/>.</param>
    public PermissionRequirement(string permissionCode)
    {
        PermissionCode = permissionCode;
    }

    /// <summary>The permission code the caller must hold.</summary>
    public string PermissionCode { get; }
}
