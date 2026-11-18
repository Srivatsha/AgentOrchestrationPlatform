// File: TenantQuotaDbContext.cs
// A deliberately narrow DbContext scoped to exactly one table, tenancy.TenantQuotas - not a
// general-purpose tenancy DbContext, because this library does not own that schema (it only
// reads TenantQuotas per this chunk's Do-not list; build-data-model-migrations owns the
// tenancy.* DDL). Kept as its own file/class because a shared DbContext spanning tenancy.Tenants,
// TenantUsers, TenantUserRoles etc. would tempt this library into schema calls beyond its
// stated scope.

using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.MultiTenancy.Infrastructure.Persistence;

/// <summary>
/// Narrow, read-oriented EF Core context mapped only to <c>tenancy.TenantQuotas</c>.
/// </summary>
public sealed class TenantQuotaDbContext : DbContext
{
    /// <summary>
    /// Creates the context with connection/provider options supplied by the consuming host's
    /// DI container (via <c>AddMultiTenancy</c>).
    /// </summary>
    /// <param name="options">The configured <see cref="DbContextOptions{TContext}"/>.</param>
    public TenantQuotaDbContext(DbContextOptions<TenantQuotaDbContext> options)
        : base(options)
    {
    }

    /// <summary>The single table this context reads.</summary>
    public DbSet<TenantQuotaRecord> TenantQuotas => Set<TenantQuotaRecord>();

    /// <summary>
    /// Maps <see cref="TenantQuotaRecord"/> onto <c>tenancy.TenantQuotas</c> exactly as defined
    /// in data-model-specification.md §4.
    /// </summary>
    /// <param name="modelBuilder">The EF Core model builder.</param>
    /// <remarks>
    /// Steps:
    /// 1. Map the entity to the tenancy schema's TenantQuotas table.
    /// 2. Key it on TenantId, matching the table's PRIMARY KEY REFERENCES tenancy.Tenants(TenantId).
    /// 3. No IHasTenant/query filter applies here deliberately - this row IS the tenant's own
    ///    quota configuration, keyed by TenantId itself, not a row scoped to a tenant by a
    ///    separate foreign key that could leak across tenants if unfiltered.
    /// </remarks>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TenantQuotaRecord>(entity =>
        {
            entity.ToTable("TenantQuotas", schema: "tenancy");
            entity.HasKey(record => record.TenantId);
            entity.Property(record => record.TenantId).ValueGeneratedNever();
        });
    }
}
