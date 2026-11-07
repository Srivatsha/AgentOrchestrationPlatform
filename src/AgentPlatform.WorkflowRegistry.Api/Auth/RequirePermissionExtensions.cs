// File: RequirePermissionExtensions.cs
// Permission enforcement for the Registry's minimal-API routes. The Registry previously had no
// authorization at all: any signed-in tenant user could edit, promote, roll back, delete or manage
// triggers. Each protected route now carries a named authorization policy (one per permission code)
// whose handler asks the platform's single IPermissionChecker (database personas). Because the check
// runs in the authorization middleware, it happens before request-body binding, so a refused caller
// gets 403 regardless of the body. The user comes from the validated "sub" claim and the tenant from
// the ambient Multi-Tenancy accessor, never from the request; the token carries identity only. The
// webhook fire route is the one route that does not use this: it authenticates by the trigger's
// shared secret.

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;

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

    /// <summary>Every code a route can require, each registered as a policy of the same name.</summary>
    public static readonly string[] All = { View, Author, Promote };
}

/// <summary>Requires the caller to hold one permission code in the ambient tenant.</summary>
public sealed class RegistryPermissionRequirement : IAuthorizationRequirement
{
    /// <summary>Creates the requirement.</summary>
    /// <param name="permissionCode">One of <see cref="RegistryPermissions"/>.</param>
    public RegistryPermissionRequirement(string permissionCode)
    {
        PermissionCode = permissionCode;
    }

    /// <summary>The permission code the caller must hold.</summary>
    public string PermissionCode { get; }
}

/// <summary>Satisfies a <see cref="RegistryPermissionRequirement"/> from the caller's database personas.</summary>
public sealed class RegistryPermissionHandler : AuthorizationHandler<RegistryPermissionRequirement>
{
    private readonly IPermissionChecker _checker;
    private readonly ITenantContextAccessor _tenant;
    private readonly ILogger<RegistryPermissionHandler> _logger;

    /// <summary>Creates the handler.</summary>
    /// <param name="checker">The platform's single permission seam (request-scoped cache only).</param>
    /// <param name="tenant">The ambient, claims-populated tenant accessor.</param>
    /// <param name="logger">Records every denial (OWASP A09).</param>
    public RegistryPermissionHandler(IPermissionChecker checker, ITenantContextAccessor tenant, ILogger<RegistryPermissionHandler> logger)
    {
        _checker = checker;
        _tenant = tenant;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the caller's user id from the validated claims; absent means the requirement is unmet.
    /// 2. Read the ambient tenant; absent means the requirement is unmet.
    /// 3. Ask IPermissionChecker; succeed when granted, otherwise log the denial (code, user, tenant,
    ///    never token contents) and leave the requirement unmet so the framework answers 403 (401 when
    ///    unauthenticated).
    /// </remarks>
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, RegistryPermissionRequirement requirement)
    {
        if (!CallerIdentity.TryGetUserId(context.User, out var userId))
        {
            return;
        }

        Guid tenantId;
        try
        {
            tenantId = _tenant.Current.Value;
        }
        catch (TenantContextNotSetException)
        {
            return;
        }

        if (await _checker.HasPermissionAsync(tenantId, userId.Value, requirement.PermissionCode).ConfigureAwait(false))
        {
            context.Succeed(requirement);
            return;
        }

        _logger.LogWarning(
            "Permission {PermissionCode} denied for user {UserId} in tenant {TenantId}.",
            requirement.PermissionCode, userId.Value, tenantId);
    }
}

/// <summary>Registration and route helpers for persona-backed permission checks.</summary>
public static class RequirePermissionExtensions
{
    /// <summary>
    /// Registers one policy per Registry permission code and the handler that answers them.
    /// </summary>
    /// <param name="services">The service collection to add to.</param>
    /// <returns>The same collection, for chaining.</returns>
    public static IServiceCollection AddRegistryPermissionPolicies(this IServiceCollection services)
    {
        services.AddScoped<IAuthorizationHandler, RegistryPermissionHandler>();
        services.AddAuthorization(options =>
        {
            foreach (var code in RegistryPermissions.All)
            {
                options.AddPolicy(code, policy => policy
                    .RequireAuthenticatedUser()
                    .AddRequirements(new RegistryPermissionRequirement(code)));
            }
        });
        return services;
    }

    /// <summary>
    /// Requires the caller to hold <paramref name="permissionCode"/> before the route runs.
    /// </summary>
    /// <param name="builder">The route to protect.</param>
    /// <param name="permissionCode">One of <see cref="RegistryPermissions"/>.</param>
    /// <typeparam name="TBuilder">The concrete route-handler builder type.</typeparam>
    /// <returns>The same builder, for chaining.</returns>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permissionCode)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(permissionCode);
}
