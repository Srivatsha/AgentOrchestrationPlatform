// File: TenantAwareModelCacheKeyFactory.cs
//
// *** Why this file exists - a real EF Core constraint discovered and proven while building this
// *** chunk's own isolation test, not a theoretical concern.
//
// TenantQueryFilterExtensions.ApplyTenantFilters builds a global query filter via reflection,
// closing over the ITenantContextAccessor instance passed to it as an ordinary captured object
// (Expression.Constant(accessor)). EF Core caches a DbContext's compiled model - filter included
// - per DbContext TYPE, building it exactly once for the process lifetime. For EF Core to
// correctly re-evaluate a filter's captured value on every subsequent query (instead of freezing
// whatever value was read the first time), the closure must be rooted at "this" - the DbContext
// instance itself - which is EF Core's own documented pattern (see
// https://learn.microsoft.com/ef/core/miscellaneous/multitenancy: "_tenant = service.Tenant"
// stored as a DbContext instance field, referenced directly in OnModelCreating). A shared
// library's extension method, called with the accessor as a plain parameter, cannot produce a
// "this"-rooted closure - by the time ApplyTenantFilters runs, the information "this accessor
// came from field X of type Y" is already gone; only the object reference remains. Proven
// empirically (see this chunk's build notes): the naive reflection-built filter returns the
// FIRST-EVER resolved tenant's data for every subsequent query, forever, once any two
// DbContext instances of the same type have been constructed with different accessor state -
// a real, silent cross-tenant leak, not a hypothetical one.
//
// The fix that keeps ApplyTenantFilters's signature and behavior exactly as specified: make the
// EF Core model cache key itself depend on the CURRENT resolved tenant. This is EF Core's own
// documented escape hatch for "I need a different model per some runtime condition" (see
// https://learn.microsoft.com/ef/core/modeling/dynamic-model, "Alternating between multiple
// models with the same DbContext type"). Whenever the resolved tenant differs from every
// previously-built model's key, EF Core rebuilds the model - re-running ApplyTenantFilters and
// baking in the CURRENT tenant correctly for that key. Practical cost: one model build per
// DISTINCT tenant ever seen by a given process (not per request) - bounded by tenant count, not
// request volume, and amortized across every future request from that same tenant.
//
// Required companion step for any consuming DbContext: implement IHasTenantContextAccessor
// (exposing the same accessor instance passed to ApplyTenantFilters) and call
// `optionsBuilder.UseTenantAwareModelCaching()` alongside the provider configuration. Both steps
// are documented in this package's README.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.Exceptions;

namespace AgentPlatform.MultiTenancy.Infrastructure.Persistence;

/// <summary>
/// EF Core model cache key factory that includes the current resolved tenant, forcing a model
/// (and therefore filter) rebuild whenever the tenant differs - see this file's header for why
/// this is required alongside <c>TenantQueryFilterExtensions.ApplyTenantFilters</c>.
/// </summary>
public sealed class TenantAwareModelCacheKeyFactory : IModelCacheKeyFactory
{
    private const string NoAccessorMarker = "__no_tenant_context_accessor__";
    private const string UnresolvedTenantMarker = "__tenant_not_yet_resolved__";

    /// <summary>
    /// Computes a model cache key that includes the context's type, whether this is a
    /// design-time build, and the currently resolved tenant (or a stable marker when no tenant
    /// is resolved yet / the context does not expose one).
    /// </summary>
    /// <param name="context">The DbContext instance requesting its model.</param>
    /// <param name="designTime">Whether this is a design-time (e.g. migrations tooling) build.</param>
    /// <returns>An opaque, equatable key EF Core uses to decide whether to reuse a cached model
    /// or build a fresh one.</returns>
    /// <remarks>
    /// Steps:
    /// 1. If the context doesn't implement IHasTenantContextAccessor, fall back to a stable
    ///    marker - the model is then cached exactly like EF Core's default behavior (once per
    ///    type), which is correct for a context with no tenant-scoped filters to begin with.
    /// 2. If the accessor hasn't resolved a tenant yet (TenantContextNotSetException), use a
    ///    second stable marker rather than letting the exception propagate - a cache-key
    ///    computation must never throw for the common "not yet resolved" case.
    /// 3. Otherwise, include the resolved TenantId itself - a different tenant produces a
    ///    different key, triggering EF Core to rebuild (and correctly re-filter) the model.
    /// </remarks>
    public object Create(DbContext context, bool designTime)
    {
        return (context.GetType(), designTime, ResolveTenantMarker(context));
    }

    /// <summary>
    /// Resolves the value to fold into the cache key for the given context's current tenant
    /// state.
    /// </summary>
    /// <param name="context">The DbContext instance requesting its model.</param>
    /// <returns>The resolved <c>TenantId</c>, or one of this factory's stable markers.</returns>
    private static object ResolveTenantMarker(DbContext context)
    {
        if (context is not IHasTenantContextAccessor accessorHolder)
        {
            return NoAccessorMarker;
        }

        try
        {
            return accessorHolder.TenantContextAccessor.Current;
        }
        catch (TenantContextNotSetException)
        {
            return UnresolvedTenantMarker;
        }
    }
}
