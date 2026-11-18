// File: RequirePermissionExtensions.cs
// Permission enforcement for the Registry's minimal-API routes. Each protected route declares a CALLER POLICY (build-
// platform-api-consolidation): the principal kind (always "user" here: these are person routes) and the persona permission
// code, for example "user:workflows.author". The single CallerAuthorizationHandler (AgentPlatform.PlatformApi.Security)
// answers every policy: it refuses a service principal, then asks the principal-aware permission checker (database
// personas for a user). Because the check runs in the authorization middleware it happens before request-body binding, so
// a refused caller gets 403 regardless of the body. The user comes from the validated "sub" claim and the tenant from the
// ambient Multi-Tenancy accessor, never from the request. The webhook fire route is the one route that does not use this:
// it is explicitly anonymous and authenticates by the trigger's shared secret.

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;

namespace AgentPlatform.WorkflowRegistry.Api.Auth;

/// <summary>The permission codes the Registry's routes require; they match the seeded <c>tenancy.Permissions</c> rows.</summary>
public static class RegistryPermissions
{
    /// <summary>Read workflows, versions, drafts, triggers, promotion state and the release overview.</summary>
    public const string View = "workflows.view";

    /// <summary>Create, update, save drafts, restore, delete and manage triggers.</summary>
    public const string Author = "workflows.author";

    /// <summary>Promote and roll back (maker-checker still applies to a permitted promoter).</summary>
    public const string Promote = "workflows.promote";

    /// <summary>Every code a route can require.</summary>
    public static readonly string[] All = { View, Author, Promote };
}

/// <summary>Route helpers for persona-backed permission checks.</summary>
public static class RequirePermissionExtensions
{
    /// <summary>
    /// Declares that only a USER principal holding <paramref name="permissionCode"/> may call the route.
    /// </summary>
    /// <param name="builder">The route to protect.</param>
    /// <param name="permissionCode">One of <see cref="RegistryPermissions"/>.</param>
    /// <typeparam name="TBuilder">The concrete route-handler builder type.</typeparam>
    /// <returns>The same builder, for chaining.</returns>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permissionCode)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireCaller(PrincipalKind.User, permissionCode);
}
