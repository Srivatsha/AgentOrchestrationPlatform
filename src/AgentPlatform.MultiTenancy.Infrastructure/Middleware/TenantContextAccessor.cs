// File: TenantContextAccessor.cs
// The concrete, middleware-populated implementation of ITenantContextAccessor.
//
// Storage is backed by a STATIC AsyncLocal<TenantId?>, not an instance field, for a subtle but
// critical reason surfaced by this chunk's own real-database isolation test (not a hypothetical
// - it failed against real SQL Server before this fix): TenantQueryFilterExtensions.ApplyTenantFilters
// bakes the ITenantContextAccessor instance passed to it into the DbContext's compiled model as
// an Expression.Constant. EF Core caches a DbContext's model per DbContext TYPE, not per
// instance/per request - so with instance-field-backed storage, the FIRST accessor instance ever
// used to build that model would be the ONLY one ever consulted; every later request's freshly
// DI-injected, freshly-populated TenantContextAccessor would be ignored by every query filter for
// the lifetime of the process, since the compiled filter still calls .Current on the frozen,
// first-ever instance. That is a total, silent cross-tenant isolation failure the moment a second
// request is served - exactly the class of bug this library exists to prevent.
//
// Backing storage with a static AsyncLocal<TenantId?> means whichever accessor instance got
// frozen into the model, its Current getter reads the SAME shared ambient slot every other
// instance also reads and writes - so it no longer matters WHICH instance the model's closure
// captured. AsyncLocal correctly scopes that slot to the logical call flow that set it (each
// ASP.NET Core request runs its own flow), so concurrent requests still cannot see each other's
// tenant.
//
// This fixes "which object's Current gets read," but it is NOT, on its own, sufficient: EF Core's
// query compiler evaluates a global filter's closure ONCE, the first time a given entity type's
// query shape compiles, and bakes the RESULT into the compiled query as a literal SQL constant -
// it does not re-invoke Current's getter on later executions merely because the getter's
// implementation changed. The second, required half of the fix is
// TenantAwareModelCacheKeyFactory (Infrastructure/Persistence), which
// folds the current tenant into EF Core's model cache key so a different tenant forces a fresh
// model (and hence a fresh filter compile reading the current value) rather than reusing the
// first tenant's frozen literal forever. See that file's header for the full account, including
// the ToQueryString() diagnostics that proved both halves were necessary.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.Exceptions;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.MultiTenancy.Infrastructure.Middleware;

/// <summary>
/// Scoped, middleware-populated implementation of <see cref="ITenantContextAccessor"/>. Backed
/// by a static <see cref="AsyncLocal{T}"/> so that every instance - including whichever one EF
/// Core's model cache freezes into a compiled query filter - reads the same, correctly
/// flow-scoped ambient value. See this file's header for why an instance field is not safe here.
/// </summary>
public sealed class TenantContextAccessor : ITenantContextAccessor
{
    private static readonly AsyncLocal<TenantId?> AmbientTenant = new();

    /// <inheritdoc />
    public TenantId Current => AmbientTenant.Value ?? throw new TenantContextNotSetException();

    /// <summary>Whether <see cref="SetCurrent"/> has already populated this call flow's tenant.</summary>
    internal bool IsResolved => AmbientTenant.Value is not null;

    /// <summary>
    /// Populates the ambient tenant for the current request/scope's logical call flow. Called
    /// exactly once per request, by <see cref="TenantResolutionMiddleware"/>, after a resolution
    /// strategy succeeds.
    /// </summary>
    /// <param name="tenantId">The resolved tenant for this scope.</param>
    /// <exception cref="InvalidOperationException">Thrown if called more than once within the
    /// same logical call flow without an intervening reset - a scope's resolved tenant must
    /// never change mid-request, since every read of <see cref="Current"/> across the request
    /// must agree.</exception>
    internal void SetCurrent(TenantId tenantId)
    {
        if (AmbientTenant.Value is not null)
        {
            throw new InvalidOperationException(
                "TenantContextAccessor.SetCurrent was called more than once for the same request " +
                "flow. The resolved tenant for a request must never change mid-request.");
        }

        AmbientTenant.Value = tenantId;
    }

    /// <summary>
    /// Clears the ambient tenant for the current logical call flow. Test-only: production code
    /// never needs to "un-resolve" a tenant mid-request, but a test simulating multiple
    /// sequential requests within one physical async flow needs a way to start each simulated
    /// request with a clean slate, the same way a real new incoming request would.
    /// </summary>
    internal static void ResetForTesting() => AmbientTenant.Value = null;

    /// <summary>
    /// Temporarily makes <paramref name="tenantId"/> the ambient tenant of the current logical call flow and returns the
    /// previous value to restore. Only <see cref="TenantScopeRunner"/> calls this, from inside an async method, so the
    /// ambient slot never leaks to the caller's flow. Used by in-process service callers (the trigger scheduler) that act
    /// for a tenant derived server-side and so never pass through the HTTP tenant-resolution middleware.
    /// </summary>
    /// <param name="tenantId">The tenant to act for.</param>
    /// <returns>The previously ambient tenant (null when none), to be passed to <see cref="Restore"/>.</returns>
    internal static TenantId? Enter(TenantId tenantId)
    {
        var previous = AmbientTenant.Value;
        AmbientTenant.Value = tenantId;
        return previous;
    }

    /// <summary>Restores the ambient tenant captured by <see cref="Enter"/>.</summary>
    /// <param name="previous">The value <see cref="Enter"/> returned.</param>
    internal static void Restore(TenantId? previous) => AmbientTenant.Value = previous;
}
