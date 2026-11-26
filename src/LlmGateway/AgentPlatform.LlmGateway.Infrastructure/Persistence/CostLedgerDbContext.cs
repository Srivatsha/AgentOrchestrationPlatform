// File: CostLedgerDbContext.cs
// A deliberately narrow DbContext scoped to exactly one table, observability.CostLedger - the
// same "one table per narrow context" pattern build-multitenancy-library's own TenantQuotaDbContext
// already established in this solution, for the same reason: this component owns exactly this one
// table (Do-not list: no other schema/table is touched), and a shared DbContext spanning other
// observability.* tables (none of which this chunk owns) would invite scope creep.

using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.LlmGateway.Infrastructure.Persistence;

/// <summary>
/// Narrow EF Core context mapped only to <c>observability.CostLedger</c>.
/// </summary>
public sealed class CostLedgerDbContext : DbContext
{
    /// <summary>Creates the context with connection/provider options supplied by the consuming host's DI container (via <c>AddLlmGateway</c>).</summary>
    /// <param name="options">The configured <see cref="DbContextOptions{TContext}"/>.</param>
    public CostLedgerDbContext(DbContextOptions<CostLedgerDbContext> options)
        : base(options)
    {
    }

    /// <summary>The single table this context reads and writes.</summary>
    public DbSet<CostLedgerRecord> CostLedgers => Set<CostLedgerRecord>();

    /// <summary>
    /// Maps <see cref="CostLedgerRecord"/> onto <c>observability.CostLedger</c> exactly as defined
    /// in data-model-specification.md §4.8.
    /// </summary>
    /// <param name="modelBuilder">The EF Core model builder.</param>
    /// <remarks>
    /// Steps:
    /// 1. Map the entity to the observability schema's CostLedger table, keyed on its own
    ///    surrogate CostLedgerId (unlike TenantQuotaDbContext's TenantQuotaRecord, which is keyed
    ///    directly by TenantId - this table has many rows per tenant, so it cannot be).
    /// 2. No IHasTenant/global query filter is applied here, deliberately - see
    ///    EfTenantTokenBudgetGuard.cs's header for the full reasoning: this component has no HTTP
    ///    host of its own, so AgentPlatform.MultiTenancy.Infrastructure.Middleware.TenantContextAccessor's
    ///    ambient-tenant-population method is internal to that assembly and unreachable from here.
    ///    Every query and write below instead takes an explicit TenantId parameter and filters on
    ///    it directly - the same explicit-parameter pattern TenantQuotaDbContext/TenantQuotaService
    ///    already uses in this exact codebase for the identical reason (a narrow reader/writer over
    ///    one specific tenant-scoped table, not an ambient-context-consuming request handler).
    /// </remarks>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CostLedgerRecord>(entity =>
        {
            entity.ToTable("CostLedger", schema: "observability");
            entity.HasKey(record => record.CostLedgerId);
            entity.Property(record => record.CostLedgerId).ValueGeneratedNever();
            entity.Property(record => record.Provider).HasMaxLength(50);
            entity.Property(record => record.Model).HasMaxLength(100);
            entity.Property(record => record.CostUsd).HasColumnType("decimal(10,4)");
            entity.HasIndex(record => new { record.TenantId, record.RecordedAt });
            entity.Property(record => record.ProjectId);
            entity.Property(record => record.UserId);
            entity.Property(record => record.ProviderKeyRef);
            entity.Property(record => record.CacheReadTokens).HasDefaultValue(0);
            entity.Property(record => record.CacheWriteTokens).HasDefaultValue(0);
            entity.HasIndex(record => record.RunId);
            entity.HasIndex(record => new { record.RunId, record.NodeKey });
        });
    }
}
