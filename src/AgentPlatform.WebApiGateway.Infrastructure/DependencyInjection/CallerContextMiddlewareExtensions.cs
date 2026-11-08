// File: CallerContextMiddlewareExtensions.cs
// Added 2026-10-29 (Tier 5). Each of the four Tier 4 chunks' ICallerContextAccessor is explicitly
// "host-populated" - see e.g. AgentPlatform.ProjectsService.Infrastructure.Context.
// CallerContextAccessor's own header: "Whichever host eventually exposes this component's services
// over HTTP... is responsible for calling SetCurrent once per request, after authenticating the
// caller." This Gateway is that host, for all four. One middleware populates all five concrete
// accessors together, immediately after tenant resolution (which already proved the same
// "resolve once per request, from the validated JWT, before any controller runs" placement for
// ITenantContextAccessor) - never per-controller, so no new controller can forget to call it.

namespace AgentPlatform.WebApiGateway.Infrastructure.DependencyInjection;

using System.Security.Claims;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

using ProjectsCallerContextAccessor = AgentPlatform.ProjectsService.Infrastructure.Context.CallerContextAccessor;
using QueuesCallerContextAccessor = AgentPlatform.QueuesService.Infrastructure.Context.CallerContextAccessor;
using AssetsCallerContextAccessor = AgentPlatform.AssetsService.Infrastructure.Context.CallerContextAccessor;
using IdentityAccessCallerContextAccessor = AgentPlatform.IdentityAccess.Infrastructure.Context.CallerContextAccessor;
using AgentCatalogCallerContextAccessor = AgentPlatform.AgentCatalog.Infrastructure.Context.CallerContextAccessor;

/// <summary>Registers the middleware that populates every Tier 4 chunk's host-populated
/// <c>ICallerContextAccessor</c> for the current request.</summary>
public static class CallerContextMiddlewareExtensions
{
    /// <remarks>
    /// Steps:
    /// 1. Read the authenticated caller's user id from the "sub" claim - the identical claim this
    ///    Gateway's existing ApprovalsController already reads per-action; centralized here so
    ///    every Tier 4 controller gets it uniformly instead of repeating the lookup.
    /// 2. If present and a valid Guid, call SetCurrent on all five concrete CallerContextAccessor
    ///    types. A request that reaches here with no "sub" claim at all (the dev-auth/health/
    ///    swagger paths this middleware is never installed on) simply skips populating anything -
    ///    those four services are never resolved on those paths anyway.
    /// 3. Call the next middleware. No cleanup/reset is needed afterward: each accessor's backing
    ///    AsyncLocal is scoped to this request's own logical call flow and is never read by a
    ///    later, unrelated request.
    /// </remarks>
    public static IApplicationBuilder UseTier4CallerContextPopulation(this IApplicationBuilder app) =>
        app.Use(async (HttpContext context, Func<Task> next) =>
        {
            var subClaim = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? context.User.FindFirst("sub")?.Value;
            if (subClaim is not null && Guid.TryParse(subClaim, out var callerId))
            {
                context.RequestServices.GetRequiredService<ProjectsCallerContextAccessor>().SetCurrent(callerId);
                context.RequestServices.GetRequiredService<QueuesCallerContextAccessor>().SetCurrent(callerId);
                context.RequestServices.GetRequiredService<AssetsCallerContextAccessor>().SetCurrent(callerId);
                context.RequestServices.GetRequiredService<IdentityAccessCallerContextAccessor>().SetCurrent(callerId);
                context.RequestServices.GetRequiredService<AgentCatalogCallerContextAccessor>().SetCurrent(callerId);
            }

            await next().ConfigureAwait(false);
        });
}
