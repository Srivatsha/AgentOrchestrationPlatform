// File: AssetsDbContext.cs
// The single EF Core DbContext for this component, for the one table under the assets schema.
//
// TENANT ISOLATION. AssetRecord carries a real TenantId column and implements IHasTenant, so
// ApplyTenantFilters attaches a real global query filter to it directly - the simplest case the
// Multi-Tenancy library supports, matching build-projects-service's ProjectsDbContext/ProjectRecord
// precedent exactly. UseTenantAwareModelCaching is the REQUIRED companion call (wired at the
// composition root, AssetsServiceCollectionExtensions.cs) - without it, the filter's closure over
// whichever ITenantContextAccessor instance first compiles AssetRecord's query shape would be
// frozen for the lifetime of the process; see that extension's own header for the full account of
// why, proven empirically by the Multi-Tenancy library's own tests.

namespace AgentPlatform.AssetsService.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.AssetsService.Infrastructure.Persistence.EntityConfigurations;
using AgentPlatform.AssetsService.Infrastructure.Persistence.Records;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;

/// <summary>EF Core context for <c>assets.Assets</c>, the one table this component owns.</summary>
public sealed class AssetsDbContext : DbContext, IHasTenantContextAccessor
{
    /// <inheritdoc />
    public ITenantContextAccessor TenantContextAccessor { get; }

    /// <summary><c>assets.Assets</c> - owned by this component. Protected by a real global tenant
    /// query filter.</summary>
    public DbSet<AssetRecord> Assets => Set<AssetRecord>();

    /// <summary>
    /// Creates the context, capturing the ambient tenant accessor both for
    /// <see cref="IHasTenantContextAccessor"/> (required by
    /// <c>TenantAwareModelCachingExtensions.UseTenantAwareModelCaching</c>) and to build the
    /// global query filter in <see cref="OnModelCreating"/>.
    /// </summary>
    /// <param name="options">EF Core context options, configured with <c>UseSqlServer</c> and
    /// <c>UseTenantAwareModelCaching</c> at the composition root.</param>
    /// <param name="tenantContextAccessor">The ambient tenant accessor.</param>
    public AssetsDbContext(DbContextOptions<AssetsDbContext> options, ITenantContextAccessor tenantContextAccessor)
        : base(options)
    {
        TenantContextAccessor = tenantContextAccessor;
    }

    /// <summary>
    /// Applies the entity configuration and the Multi-Tenancy library's global tenant filter.
    /// </summary>
    /// <param name="modelBuilder">The model builder EF Core provides.</param>
    /// <remarks>
    /// Steps:
    /// 1. Apply AssetRecordConfiguration.
    /// 2. Call ApplyTenantFilters, which walks the now-configured model for every IHasTenant
    ///    entity type (here: only AssetRecord) and attaches the real Multi-Tenancy library's
    ///    global query filter to it - never a locally-reimplemented equivalent.
    /// </remarks>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfiguration(new AssetRecordConfiguration());

        modelBuilder.ApplyTenantFilters(TenantContextAccessor);
    }
}
