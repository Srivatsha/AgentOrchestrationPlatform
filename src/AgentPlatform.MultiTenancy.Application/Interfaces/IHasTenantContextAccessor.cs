// File: IHasTenantContextAccessor.cs
// A small opt-in interface a consuming service's DbContext implements to expose its own
// constructor-injected ITenantContextAccessor back to this library's
// TenantAwareModelCacheKeyFactory (Infrastructure/Persistence). It exists because of a genuine
// EF Core constraint documented on TenantAwareModelCacheKeyFactory's own file header: a global
// query filter built by a shared library's reflection-based extension method (ApplyTenantFilters)
// closes over the accessor as an ordinary captured object, not as a "this"-rooted DbContext
// member access - the one shape EF Core natively re-evaluates per DbContext instance. Without
// this interface, TenantAwareModelCacheKeyFactory would have no generic way to find "the current
// tenant" on an arbitrary consuming DbContext to include in its cache key.

namespace AgentPlatform.MultiTenancy.Application.Interfaces;

/// <summary>
/// Implemented by a consuming service's <c>DbContext</c> to expose the same
/// <see cref="ITenantContextAccessor"/> instance it passed to
/// <c>TenantQueryFilterExtensions.ApplyTenantFilters</c>, so
/// <c>TenantAwareModelCacheKeyFactory</c> can read the current tenant when computing a model
/// cache key.
/// </summary>
public interface IHasTenantContextAccessor
{
    /// <summary>The same accessor instance this context passed to <c>ApplyTenantFilters</c>.</summary>
    ITenantContextAccessor TenantContextAccessor { get; }
}
