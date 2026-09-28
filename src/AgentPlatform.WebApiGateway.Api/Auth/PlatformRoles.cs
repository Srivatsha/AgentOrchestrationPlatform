// File: PlatformRoles.cs
// The closed set of role claim values this component's authorization policies check against.
// Kept as named constants (never a magic string typed inline at each policy registration or each
// DevAuthController request) so a typo in a role name fails to compile rather than silently
// creating a policy nobody can ever satisfy.

namespace AgentPlatform.WebApiGateway.Api.Auth;

/// <summary>The platform's role vocabulary, as read from the <c>role</c> claim.</summary>
public static class PlatformRoles
{
    /// <summary>Can start and read runs.</summary>
    public const string Operator = "Operator";

    /// <summary>Can read runs only.</summary>
    public const string Viewer = "Viewer";

    /// <summary>Can resolve approval tasks.</summary>
    public const string Approver = "Approver";

    /// <summary>Can do everything the other three roles can.</summary>
    public const string Admin = "Admin";
}
