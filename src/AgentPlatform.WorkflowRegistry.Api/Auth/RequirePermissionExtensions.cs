// File: RequirePermissionExtensions.cs
// Permission enforcement for the Registry's minimal-API routes. The Registry previously had no
// authorization at all: any signed-in tenant user could edit, promote, roll back, delete or manage
// triggers. RequirePermission adds an endpoint filter that asks the platform's single
// IPermissionChecker (database personas) before the handler runs. The user comes from the validated
// "sub" claim and the tenant from the ambient Multi-Tenancy accessor, never from the request; the
// token carries identity only. The webhook fire route is the one route that does not use this: it
// authenticates by the trigger's shared secret.

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.Exceptions;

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
}

/// <summary>Adds a persona-backed permission check to a route.</summary>
public static class RequirePermissionExtensions
{
    /// <summary>
    /// Requires the caller to hold <paramref name="permissionCode"/> before the route's handler runs.
    /// </summary>
    /// <param name="builder">The route to protect.</param>
    /// <param name="permissionCode">One of <see cref="RegistryPermissions"/>.</param>
    /// <typeparam name="TBuilder">The concrete route-handler builder type.</typeparam>
    /// <returns>The same builder, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the caller's user id from the validated claims; absent means 401.
    /// 2. Read the ambient tenant; absent means 401.
    /// 3. Ask IPermissionChecker; a missing grant is logged (OWASP A09) and answers 403.
    /// 4. Otherwise run the handler.
    /// </remarks>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permissionCode)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (!CallerIdentity.TryGetUserId(http.User, out var userId))
            {
                return Results.Unauthorized();
            }

            Guid tenantId;
            try
            {
                tenantId = http.RequestServices.GetRequiredService<ITenantContextAccessor>().Current.Value;
            }
            catch (TenantContextNotSetException)
            {
                return Results.Unauthorized();
            }

            var checker = http.RequestServices.GetRequiredService<IPermissionChecker>();
            if (!await checker.HasPermissionAsync(tenantId, userId.Value, permissionCode).ConfigureAwait(false))
            {
                http.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("AgentPlatform.WorkflowRegistry.Api.Authorization")
                    .LogWarning(
                        "Permission {PermissionCode} denied for user {UserId} in tenant {TenantId} on {Method} {Path}.",
                        permissionCode, userId.Value, tenantId, http.Request.Method, http.Request.Path);
                return Results.Problem(
                    title: "You do not have permission to do this.",
                    statusCode: StatusCodes.Status403Forbidden);
            }

            return await next(context).ConfigureAwait(false);
        });

        return builder;
    }
}
