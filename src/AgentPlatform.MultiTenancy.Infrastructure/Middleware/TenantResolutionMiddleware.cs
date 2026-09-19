// File: TenantResolutionMiddleware.cs
// The one composition-root piece that walks the fixed, ordered strategy pipeline and populates
// TenantContextAccessor for the rest of the request. This is where "a request that resolves to
// no tenant is rejected outright - no default-tenant fallback exists anywhere" (this chunk's
// Definition of Done) is actually enforced: if every strategy returns null, the request is
// short-circuited with 401 before it ever reaches a controller/endpoint, and the ambient
// accessor is left unset (reading it later throws TenantContextNotSetException rather than
// defaulting).

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

using AgentPlatform.MultiTenancy.Application.Interfaces;

namespace AgentPlatform.MultiTenancy.Infrastructure.Middleware;

/// <summary>
/// ASP.NET Core middleware that resolves the current tenant via the registered, ordered
/// <see cref="ITenantResolutionStrategy"/> pipeline and populates the request's
/// <see cref="TenantContextAccessor"/>, or fails the request closed if none resolve.
/// </summary>
public sealed class TenantResolutionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<TenantResolutionMiddleware> _logger;

    /// <summary>
    /// Creates the middleware instance. Constructed once per application by the ASP.NET Core
    /// pipeline builder, per standard middleware lifetime rules.
    /// </summary>
    /// <param name="next">The next delegate in the request pipeline.</param>
    /// <param name="logger">Logger used to record resolution failures for investigation.</param>
    public TenantResolutionMiddleware(RequestDelegate next, ILogger<TenantResolutionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    /// <summary>
    /// Resolves the tenant for this request and either continues the pipeline or rejects the
    /// request outright.
    /// </summary>
    /// <param name="context">The current request's <see cref="HttpContext"/>.</param>
    /// <param name="strategies">
    /// The registered resolution strategies, tried in DI registration order - this is the fixed,
    /// documented order required by component-technical-specification.md §12's Security
    /// checklist. <c>AddMultiTenancy</c> registers <see cref="Resolution.ClaimBasedTenantResolutionStrategy"/>
    /// first; any additional strategy registered via <c>AddTenantResolutionStrategy&lt;T&gt;</c>
    /// is tried after it, never before, and a consuming service cannot reorder this per-request.
    /// </param>
    /// <param name="accessor">The scoped accessor to populate once a strategy succeeds.</param>
    /// <exception cref="InvalidOperationException">Propagated if <paramref name="accessor"/> has
    /// already been populated for this scope (a middleware-ordering bug).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Try each strategy in registration order; the first non-null result wins and later
    ///    strategies are not consulted.
    /// 2. If a strategy resolves a tenant, populate the accessor and continue the pipeline.
    /// 3. If every strategy returns null, log a warning and reject the request with 401 -
    ///    the pipeline's _next delegate is never invoked, and the accessor is left unset, so
    ///    there is no path by which a default or fallback tenant reaches downstream code.
    /// </remarks>
    public async Task InvokeAsync(
        HttpContext context,
        IEnumerable<ITenantResolutionStrategy> strategies,
        TenantContextAccessor accessor)
    {
        foreach (var strategy in strategies)
        {
            var resolved = await strategy.TryResolveAsync(context).ConfigureAwait(false);
            if (resolved is { } tenantId)
            {
                accessor.SetCurrent(tenantId);
                await _next(context).ConfigureAwait(false);
                return;
            }
        }

        _logger.LogWarning(
            "No tenant resolution strategy could resolve a tenant for request {Method} {Path}. " +
            "Rejecting outright - no default tenant exists.",
            context.Request.Method,
            context.Request.Path);

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "tenant_not_resolved",
            message = "This request could not be attributed to a tenant and was rejected."
        }).ConfigureAwait(false);
    }
}
