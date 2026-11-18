// File: TenantAwareModelCachingExtensions.cs
// The one-line DbContextOptionsBuilder call a consuming service adds alongside its provider
// configuration (UseSqlServer, etc.) to install TenantAwareModelCacheKeyFactory. Kept as its own
// extension class (mirroring MultiTenancyApplicationBuilderExtensions/
// MultiTenancyServiceCollectionExtensions's one-thing-per-file pattern) since it's a distinct
// composition-root call site (DbContextOptionsBuilder, not IServiceCollection/IApplicationBuilder).

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace AgentPlatform.MultiTenancy.Infrastructure.Persistence;

/// <summary>
/// Installs <see cref="TenantAwareModelCacheKeyFactory"/> into a <see cref="DbContextOptionsBuilder"/>.
/// </summary>
public static class TenantAwareModelCachingExtensions
{
    /// <summary>
    /// Replaces EF Core's default model cache key factory with one that includes the current
    /// resolved tenant - required alongside
    /// <c>TenantQueryFilterExtensions.ApplyTenantFilters</c> for the tenant filter to actually
    /// take effect per tenant rather than freezing at whichever tenant's request happens to
    /// build the model first. See <see cref="TenantAwareModelCacheKeyFactory"/>'s file header
    /// for the full explanation.
    /// </summary>
    /// <param name="optionsBuilder">The options builder being configured, typically inside
    /// <c>AddDbContext&lt;TContext&gt;(options => ...)</c> alongside the provider call
    /// (<c>UseSqlServer</c>, etc.).</param>
    /// <typeparam name="TContext">The consuming DbContext type - kept generic (rather than the
    /// non-generic <c>DbContextOptionsBuilder</c>) so the result still chains into
    /// <c>.Options</c> as a <c>DbContextOptions&lt;TContext&gt;</c>, matching every other builder
    /// call in this chain (<c>UseSqlServer</c>, etc.).</typeparam>
    /// <returns>The same <paramref name="optionsBuilder"/>, for chaining.</returns>
    public static DbContextOptionsBuilder<TContext> UseTenantAwareModelCaching<TContext>(this DbContextOptionsBuilder<TContext> optionsBuilder)
        where TContext : DbContext
    {
        optionsBuilder.ReplaceService<IModelCacheKeyFactory, TenantAwareModelCacheKeyFactory>();
        return optionsBuilder;
    }
}
