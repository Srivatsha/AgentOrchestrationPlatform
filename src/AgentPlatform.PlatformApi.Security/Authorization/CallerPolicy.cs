// File: CallerPolicy.cs
// Policies name BOTH the principal kind and the permission (build-platform-api-consolidation). A policy name is
// the whole declaration, for example "user:runs.view" or "service:svc.approval-tasks.create", so every endpoint,
// controller action or minimal-API route, states who may call it and what they must hold in one string that the
// route-enumeration test can read back from the endpoint metadata. A user route that any signed-in tenant member
// may call (the service behind it applies its own rule) is declared "user:*authenticated"; there is no such form
// for a service, which must always hold a service permission.

namespace AgentPlatform.PlatformApi.Security.Authorization;

using AgentPlatform.IdentityAccess.Application.Models;

/// <summary>Builds and parses caller policy names.</summary>
public static class CallerPolicy
{
    /// <summary>The permission token meaning "any authenticated user, no persona permission" (users only).</summary>
    public const string AuthenticatedOnlyToken = "*authenticated";

    /// <summary>The policy name for a user route requiring <paramref name="permissionCode"/>.</summary>
    /// <param name="permissionCode">A user permission code.</param>
    /// <returns>The policy name.</returns>
    public static string User(string permissionCode) => "user:" + permissionCode;

    /// <summary>The policy name for a user route that accepts any signed-in user (the service behind it decides).</summary>
    public static string UserAuthenticated => "user:" + AuthenticatedOnlyToken;

    /// <summary>The policy name for a service route requiring <paramref name="permissionCode"/>.</summary>
    /// <param name="permissionCode">A <c>svc.*</c> service permission code.</param>
    /// <returns>The policy name.</returns>
    public static string Service(string permissionCode) => "service:" + permissionCode;

    /// <summary>Builds a policy name from its parts.</summary>
    /// <param name="kind">The principal kind.</param>
    /// <param name="permissionCode">The permission code, or null for authenticated-only (users only).</param>
    /// <returns>The policy name.</returns>
    /// <exception cref="ArgumentException">A service policy without a permission.</exception>
    public static string Build(PrincipalKind kind, string? permissionCode)
    {
        if (kind == PrincipalKind.Service && string.IsNullOrWhiteSpace(permissionCode))
        {
            throw new ArgumentException("A service policy must name a service permission.");
        }

        return kind == PrincipalKind.User
            ? "user:" + (string.IsNullOrWhiteSpace(permissionCode) ? AuthenticatedOnlyToken : permissionCode)
            : "service:" + permissionCode;
    }

    /// <summary>Parses a policy name.</summary>
    /// <param name="policyName">The policy name.</param>
    /// <param name="kind">The principal kind.</param>
    /// <param name="permissionCode">The permission code, or null for authenticated-only.</param>
    /// <returns>True when the name is a well-formed caller policy.</returns>
    public static bool TryParse(string? policyName, out PrincipalKind kind, out string? permissionCode)
    {
        kind = default;
        permissionCode = null;
        if (string.IsNullOrWhiteSpace(policyName))
        {
            return false;
        }

        var name = policyName;

        string code;
        if (name.StartsWith("user:", StringComparison.Ordinal))
        {
            kind = PrincipalKind.User;
            code = name["user:".Length..];
        }
        else if (name.StartsWith("service:", StringComparison.Ordinal))
        {
            kind = PrincipalKind.Service;
            code = name["service:".Length..];
        }
        else
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        if (code == AuthenticatedOnlyToken)
        {
            if (kind == PrincipalKind.Service)
            {
                return false;
            }

            permissionCode = null;
            return true;
        }

        if (kind == PrincipalKind.Service && !code.StartsWith("svc.", StringComparison.Ordinal))
        {
            return false;
        }

        permissionCode = code;
        return true;
    }
}
