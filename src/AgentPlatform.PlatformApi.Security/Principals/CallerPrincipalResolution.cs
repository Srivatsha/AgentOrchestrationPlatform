// File: CallerPrincipalResolution.cs
// Turns a validated token into exactly one CallerPrincipal per request. The principal KIND is decided by which
// authentication scheme validated the token (the scheme stamps the PrincipalKindClaim after stripping any claim of
// that name the token itself carried), never by a claim the caller could choose. A user principal is the token's
// tenant and subject (today's resolution). A service principal is the token's client id looked up in
// tenancy.ServiceAccounts (must be active) plus the token's single acting tenant. A service principal never gets a
// persona lookup, and a user principal never gets a service-permission lookup.

namespace AgentPlatform.PlatformApi.Security.Principals;

using System.Security.Claims;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.Exceptions;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

/// <summary>The claims the platform's two authentication schemes stamp and read.</summary>
public static class PlatformClaims
{
    /// <summary>Stamped by the validating scheme: "user" or "service". Never taken from the token itself.</summary>
    public const string PrincipalKind = "ap_principal_kind";

    /// <summary>The value for a person.</summary>
    public const string KindUser = "user";

    /// <summary>The value for a service.</summary>
    public const string KindService = "service";

    /// <summary>Claim marking a token as a service token (required on the service scheme).</summary>
    public const string TokenUse = "token_use";

    /// <summary>The value of <see cref="TokenUse"/> for a service token.</summary>
    public const string ServiceTokenUse = "service";

    /// <summary>The service token's client id claim (falls back to <c>sub</c>).</summary>
    public const string ClientId = "client_id";
}

/// <summary>The request-scoped holder of the resolved principal.</summary>
public interface ICallerPrincipalAccessor
{
    /// <summary>Gets the resolved principal, or null when the request is anonymous or the caller could not be resolved.</summary>
    CallerPrincipal? Current { get; }
}

/// <summary>Scoped implementation, populated by <see cref="CallerPrincipalMiddleware"/>.</summary>
public sealed class CallerPrincipalAccessor : ICallerPrincipalAccessor
{
    /// <inheritdoc />
    public CallerPrincipal? Current { get; internal set; }
}

/// <summary>Resolves <see cref="CallerPrincipalAccessor.Current"/> after authentication and tenant resolution.</summary>
public sealed class CallerPrincipalMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<CallerPrincipalMiddleware> _logger;

    /// <summary>Creates the middleware.</summary>
    /// <param name="next">The next delegate.</param>
    /// <param name="logger">Logger for unresolved callers (OWASP A09).</param>
    public CallerPrincipalMiddleware(RequestDelegate next, ILogger<CallerPrincipalMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    /// <summary>Resolves the principal for this request and continues.</summary>
    /// <param name="context">The request.</param>
    /// <param name="accessor">The scoped accessor to populate.</param>
    /// <param name="tenant">The validated tenant context.</param>
    /// <param name="serviceAccounts">Registered service accounts.</param>
    /// <returns>A task.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Anonymous requests get no principal.
    /// 2. Read the kind stamped by the validating scheme and the acting tenant from the tenant context.
    /// 3. User: the subject must be a real GUID; the principal is (tenant, subject).
    /// 4. Service: the client id (client_id, else sub) must be an ACTIVE registered account; the principal is (acting tenant, account, client id).
    /// 5. Anything else (missing kind, bad subject, unknown or inactive account) leaves no principal, which every protected route then refuses with 403.
    /// </remarks>
    public async Task InvokeAsync(HttpContext context, CallerPrincipalAccessor accessor, ITenantContextAccessor tenant, IServiceAccountReader serviceAccounts)
    {
        var user = context.User;
        if (user.Identity?.IsAuthenticated == true)
        {
            accessor.Current = await ResolveAsync(context, user, tenant, serviceAccounts).ConfigureAwait(false);
        }

        await _next(context).ConfigureAwait(false);
    }

    private async Task<CallerPrincipal?> ResolveAsync(HttpContext context, ClaimsPrincipal user, ITenantContextAccessor tenant, IServiceAccountReader serviceAccounts)
    {
        Guid tenantId;
        try
        {
            tenantId = tenant.Current.Value;
        }
        catch (TenantContextNotSetException)
        {
            return null;
        }

        var kind = user.FindFirst(PlatformClaims.PrincipalKind)?.Value;
        if (kind == PlatformClaims.KindUser)
        {
            var sub = user.FindFirst("sub")?.Value ?? user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (Guid.TryParse(sub, out var userId) && userId != Guid.Empty && tenantId != Guid.Empty)
            {
                return CallerPrincipal.ForUser(tenantId, userId);
            }

            _logger.LogWarning("A user token without a valid subject was refused for {Method} {Path}.", context.Request.Method, context.Request.Path);
            return null;
        }

        if (kind == PlatformClaims.KindService)
        {
            var clientId = user.FindFirst(PlatformClaims.ClientId)?.Value ?? user.FindFirst("sub")?.Value;
            var account = string.IsNullOrWhiteSpace(clientId)
                ? null
                : await serviceAccounts.FindActiveByClientIdAsync(clientId, context.RequestAborted).ConfigureAwait(false);
            if (account is null || tenantId == Guid.Empty)
            {
                _logger.LogWarning(
                    "A service token for client {ClientId} was refused for {Method} {Path}: not a registered, active service account.",
                    clientId ?? "(none)", context.Request.Method, context.Request.Path);
                return null;
            }

            return CallerPrincipal.ForService(tenantId, account.ServiceAccountId, account.ClientId);
        }

        return null;
    }
}

/// <summary>Registration helpers for principal resolution.</summary>
public static class CallerPrincipalExtensions
{
    /// <summary>Registers the scoped principal accessor.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddCallerPrincipals(this IServiceCollection services)
    {
        services.AddScoped<CallerPrincipalAccessor>();
        services.AddScoped<ICallerPrincipalAccessor>(sp => sp.GetRequiredService<CallerPrincipalAccessor>());
        return services;
    }

    /// <summary>Adds the principal resolution middleware. Call after authentication and tenant resolution, before authorization.</summary>
    /// <param name="app">The pipeline.</param>
    /// <returns>The same pipeline.</returns>
    public static IApplicationBuilder UseCallerPrincipals(this IApplicationBuilder app) => app.UseMiddleware<CallerPrincipalMiddleware>();
}
