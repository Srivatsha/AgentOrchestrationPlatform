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
    /// <param name="allowTriggerCaller">
    /// True only for the run-start policy: an enabled trigger of the tenant is admitted at the policy
    /// level (the body's workflow is then checked by <see cref="StartWorkflowRequirement"/>). Every other
    /// policy, rerun included, leaves this false so a trigger caller is never admitted.
    /// </param>
    public PermissionRequirement(string permissionCode, bool allowTriggerCaller = false)
    {
        PermissionCode = permissionCode;
        AllowTriggerCaller = allowTriggerCaller;
    }

    /// <summary>The permission code the caller must hold.</summary>
    public string PermissionCode { get; }

    /// <summary>Whether the interim enabled-trigger fallback may satisfy this requirement.</summary>
    public bool AllowTriggerCaller { get; }
}
