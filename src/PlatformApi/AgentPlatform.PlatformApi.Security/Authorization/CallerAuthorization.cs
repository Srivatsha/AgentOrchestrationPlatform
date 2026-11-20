// File: CallerAuthorization.cs
// The one authorization seam of the Platform API: the requirement, the attribute and route extension that declare it,
// the policy provider that builds a policy from a "kind:permission" name, and the single handler that serves every
// policy (controllers and minimal APIs alike). The handler enforces, in one place, that
//   - a person route refuses a service principal and a service (internal) route refuses a user principal, and
//   - the permission is answered by IPrincipalPermissionChecker (personas for users, the service permission set for services).
// Anything not declared falls to a deny-by-default fallback policy (OWASP A05).
// build-platform-audit (T2): every refusal stashes its fixed reason (PrincipalUnresolved, WrongPrincipalKind, PermissionMissing), the permission
// and the required kind in the request items; the request audit middleware writes the coalesced 403 row from them.

namespace AgentPlatform.PlatformApi.Security.Authorization;

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Principals;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>Requires a caller of one principal kind holding one permission (or merely authenticated, for users).</summary>
public sealed class CallerRequirement : IAuthorizationRequirement
{
    /// <summary>Creates the requirement.</summary>
    /// <param name="kind">The principal kind the route accepts.</param>
    /// <param name="permissionCode">The permission, or null for "any authenticated user" (users only).</param>
    public CallerRequirement(PrincipalKind kind, string? permissionCode)
    {
        Kind = kind;
        PermissionCode = permissionCode;
    }

    /// <summary>Gets the accepted principal kind.</summary>
    public PrincipalKind Kind { get; }

    /// <summary>Gets the required permission code; null means any authenticated user.</summary>
    public string? PermissionCode { get; }
}

/// <summary>
/// Declares, on a controller or action, who may call it and what they must hold. It IS an <c>[Authorize]</c>
/// attribute whose policy name encodes both, so the endpoint metadata the framework already builds carries the declaration.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class AuthorizeCallerAttribute : AuthorizeAttribute
{
    /// <summary>Declares a route for <paramref name="kind"/> callers holding <paramref name="permissionCode"/>.</summary>
    /// <param name="kind">The accepted principal kind.</param>
    /// <param name="permissionCode">The permission code, or null for any authenticated user (users only).</param>
    public AuthorizeCallerAttribute(PrincipalKind kind, string? permissionCode = null)
        : base(CallerPolicy.Build(kind, permissionCode))
    {
    }
}

/// <summary>Route-builder helper for minimal APIs.</summary>
public static class CallerRouteExtensions
{
    /// <summary>Declares who may call a minimal-API route and what they must hold.</summary>
    /// <typeparam name="TBuilder">The builder type.</typeparam>
    /// <param name="builder">The route or group.</param>
    /// <param name="kind">The accepted principal kind.</param>
    /// <param name="permissionCode">The permission code, or null for any authenticated user (users only).</param>
    /// <returns>The same builder.</returns>
    public static TBuilder RequireCaller<TBuilder>(this TBuilder builder, PrincipalKind kind, string? permissionCode = null)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(CallerPolicy.Build(kind, permissionCode));
}

/// <summary>Builds a policy from a "kind:permission" name; every other name goes to the default provider.</summary>
public sealed class CallerPolicyProvider : DefaultAuthorizationPolicyProvider
{
    /// <summary>Creates the provider.</summary>
    /// <param name="options">The authorization options.</param>
    public CallerPolicyProvider(IOptions<AuthorizationOptions> options)
        : base(options)
    {
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. A name that parses as a caller policy becomes an authenticated-user policy with one CallerRequirement.
    /// 2. Anything else is looked up in the registered named policies (none expected), so an unknown name stays unknown.
    /// </remarks>
    public override Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (CallerPolicy.TryParse(policyName, out var kind, out var code))
        {
            var policy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .AddRequirements(new CallerRequirement(kind, code))
                .Build();
            return Task.FromResult<AuthorizationPolicy?>(policy);
        }

        return base.GetPolicyAsync(policyName);
    }
}

/// <summary>The single handler behind every caller policy.</summary>
public sealed class CallerAuthorizationHandler : AuthorizationHandler<CallerRequirement>
{
    private readonly ICallerPrincipalAccessor _principal;
    private readonly IPrincipalPermissionChecker _checker;
    private readonly ILogger<CallerAuthorizationHandler> _logger;

    /// <summary>Creates the handler.</summary>
    /// <param name="principal">The request's resolved principal.</param>
    /// <param name="checker">The principal-aware permission checker.</param>
    /// <param name="logger">Records every denial (OWASP A09).</param>
    public CallerAuthorizationHandler(
        ICallerPrincipalAccessor principal,
        IPrincipalPermissionChecker checker,
        ILogger<CallerAuthorizationHandler> logger)
    {
        _principal = principal;
        _checker = checker;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. No resolved principal (for example an unknown or inactive service account) leaves the requirement unmet: 403.
    /// 2. A principal of the wrong kind fails the requirement outright (person routes refuse services, internal routes refuse users).
    /// 3. A user route declared authenticated-only succeeds for a user principal.
    /// 4. Otherwise ask IPrincipalPermissionChecker for the declared code and succeed when granted.
    /// 5. Log the denial (kind, id, tenant, code; never token contents) and leave the requirement unmet.
    /// Every refusal path first stashes its reason code for the audited 403 row (build-platform-audit).
    /// </remarks>
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, CallerRequirement requirement)
    {
        var principal = _principal.Current;
        var http = context.Resource as HttpContext;
        if (principal is null)
        {
            http?.StashAccessFailure("PrincipalUnresolved", requirement.PermissionCode);
            _logger.LogWarning("Authorization denied: no caller principal could be resolved for the authenticated request.");
            return;
        }

        if (principal.Kind != requirement.Kind)
        {
            http?.StashAccessFailure("WrongPrincipalKind", requirement.PermissionCode, requirement.Kind.ToString());
            _logger.LogWarning(
                "Authorization denied: a {ActualKind} principal called a route that accepts {RequiredKind} callers only (tenant {TenantId}, caller {Caller}).",
                principal.Kind, requirement.Kind, principal.TenantId, Describe(principal));
            context.Fail();
            return;
        }

        if (requirement.PermissionCode is null)
        {
            if (principal.Kind == PrincipalKind.User)
            {
                context.Succeed(requirement);
            }

            return;
        }

        if (await _checker.HasPermissionAsync(principal, requirement.PermissionCode).ConfigureAwait(false))
        {
            context.Succeed(requirement);
            return;
        }

        http?.StashAccessFailure("PermissionMissing", requirement.PermissionCode);
        _logger.LogWarning(
            "Permission {PermissionCode} denied for {Kind} caller {Caller} in tenant {TenantId}.",
            requirement.PermissionCode, principal.Kind, Describe(principal), principal.TenantId);
    }

    private static string Describe(CallerPrincipal p) => p.Kind == PrincipalKind.User ? p.UserId.ToString()! : p.ClientId!;
}
