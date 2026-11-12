// File: LlmSettingsDbContext.cs
// A narrow DbContext over the llm schema (routes, chain entries, provider key rows, tenant settings), in
// the same "one narrow context per owned table set" style as CostLedgerDbContext. Registered through
// AddDbContextFactory so singleton services (the routing cache) and scoped services can both create short
// lived contexts. No IHasTenant global filter: every query below filters by an explicit TenantId, for the
// same reason EfTenantTokenBudgetGuard documents (this library has no HTTP pipeline that sets an ambient tenant).

using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.LlmGateway.Infrastructure.Persistence;

/// <summary>EF Core context for the llm schema.</summary>
public sealed class LlmSettingsDbContext : DbContext
{
    /// <summary>Creates the context.</summary>
    /// <param name="options">The configured options.</param>
    public LlmSettingsDbContext(DbContextOptions<LlmSettingsDbContext> options)
        : base(options)
    {
    }

    /// <summary>llm.Routes.</summary>
    public DbSet<RouteRecord> Routes => Set<RouteRecord>();

    /// <summary>llm.RouteChainEntries.</summary>
    public DbSet<RouteChainEntryRecord> RouteChainEntries => Set<RouteChainEntryRecord>();

    /// <summary>llm.TenantProviderKeys.</summary>
    public DbSet<TenantProviderKeyRecord> TenantProviderKeys => Set<TenantProviderKeyRecord>();

    /// <summary>llm.ProjectProviderKeys.</summary>
    public DbSet<ProjectProviderKeyRecord> ProjectProviderKeys => Set<ProjectProviderKeyRecord>();

    /// <summary>llm.TenantSettings.</summary>
    public DbSet<TenantSettingsRecord> TenantSettings => Set<TenantSettingsRecord>();

    /// <summary>Maps the records onto the llm tables.</summary>
    /// <param name="modelBuilder">The model builder.</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RouteRecord>(e =>
        {
            e.ToTable("Routes", "llm");
            e.HasKey(r => r.RouteId);
            e.Property(r => r.RouteId).ValueGeneratedNever();
            e.Property(r => r.RouteKey).HasMaxLength(100);
            e.Property(r => r.RouteKind).HasMaxLength(20);
            e.HasIndex(r => new { r.TenantId, r.RouteKind, r.RouteKey }).IsUnique();
            e.HasMany(r => r.Entries).WithOne().HasForeignKey(x => x.RouteId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RouteChainEntryRecord>(e =>
        {
            e.ToTable("RouteChainEntries", "llm");
            e.HasKey(x => new { x.RouteId, x.Ordinal });
            e.Property(x => x.ProviderId).HasMaxLength(50);
            e.Property(x => x.ModelId).HasMaxLength(200);
            e.Property(x => x.InputPricePer1KUsd).HasPrecision(18, 6);
            e.Property(x => x.OutputPricePer1KUsd).HasPrecision(18, 6);
        });

        modelBuilder.Entity<TenantProviderKeyRecord>(e =>
        {
            e.ToTable("TenantProviderKeys", "llm");
            e.HasKey(k => k.ProviderKeyId);
            e.Property(k => k.ProviderKeyId).ValueGeneratedNever();
            ConfigureKeyColumns(e);
        });

        modelBuilder.Entity<ProjectProviderKeyRecord>(e =>
        {
            e.ToTable("ProjectProviderKeys", "llm");
            e.HasKey(k => k.ProviderKeyId);
            e.Property(k => k.ProviderKeyId).ValueGeneratedNever();
            ConfigureKeyColumns(e);
        });

        modelBuilder.Entity<TenantSettingsRecord>(e =>
        {
            e.ToTable("TenantSettings", "llm");
            e.HasKey(s => s.TenantId);
            e.Property(s => s.TenantId).ValueGeneratedNever();
        });
    }

    /// <summary>Applies the column limits shared by both key tables.</summary>
    private static void ConfigureKeyColumns<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> e)
        where T : ProviderKeyRecordBase
    {
        e.Property(k => k.ProviderId).HasMaxLength(50);
        e.Property(k => k.Last4).HasMaxLength(4);
        e.Property(k => k.StorageKind).HasMaxLength(20);
        e.Property(k => k.VaultPath).HasMaxLength(500);
        e.Property(k => k.Nonce).HasMaxLength(12);
        e.Property(k => k.Tag).HasMaxLength(16);
        e.Property(k => k.KekId).HasMaxLength(50);
    }
}
