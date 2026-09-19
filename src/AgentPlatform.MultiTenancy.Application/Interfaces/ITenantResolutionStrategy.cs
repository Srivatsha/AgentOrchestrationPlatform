// File: ITenantResolutionStrategy.cs
// One strategy in the ordered resolution pipeline the TenantResolutionMiddleware walks. Kept as
// its own interface (OCP) so a new strategy - subdomain-based, header-based - is added by
// implementing this interface and registering it, without touching any existing strategy or
// the middleware itself. LSP: every implementation returns the same TenantId? shape, null
// meaning "this strategy found nothing," never an exception for the not-found case, so the
// pipeline can try the next strategy uniformly regardless of which concrete strategy it holds.

using Microsoft.AspNetCore.Http;

using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.MultiTenancy.Application.Interfaces;

/// <summary>One strategy for resolving a tenant from an incoming request.</summary>
public interface ITenantResolutionStrategy
{
    /// <summary>
    /// Attempts to resolve a tenant identity from the given request context.
    /// </summary>
    /// <param name="context">The current request's <see cref="HttpContext"/>.</param>
    /// <returns>The resolved tenant, or null if this strategy found no match - never throws for
    /// "not found."</returns>
    Task<TenantId?> TryResolveAsync(HttpContext context);
}
