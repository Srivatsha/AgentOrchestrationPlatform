// File: MultiTenancyApplicationBuilderExtensions.cs
// Kept separate from MultiTenancyServiceCollectionExtensions (which registers services into the
// DI container) because this one wires the HTTP request pipeline itself - two distinct
// composition-root concerns a consuming service's Program.cs calls at two different points
// (builder.Services.AddMultiTenancy(...) vs app.UseTenantResolution()).

using Microsoft.AspNetCore.Builder;

using AgentPlatform.MultiTenancy.Infrastructure.Middleware;

namespace AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;

/// <summary>
/// Registers <see cref="TenantResolutionMiddleware"/> into an <see cref="IApplicationBuilder"/>
/// pipeline.
/// </summary>
public static class MultiTenancyApplicationBuilderExtensions
{
    /// <summary>
    /// Adds tenant resolution to the request pipeline. Must be placed after authentication
    /// middleware (the claim-based strategy needs <c>HttpContext.User</c> populated) and before
    /// any endpoint that touches tenant-scoped data.
    /// </summary>
    /// <param name="app">The application builder to add the middleware to.</param>
    /// <returns>The same <paramref name="app"/> instance, for chaining.</returns>
    public static IApplicationBuilder UseTenantResolution(this IApplicationBuilder app)
    {
        return app.UseMiddleware<TenantResolutionMiddleware>();
    }
}
