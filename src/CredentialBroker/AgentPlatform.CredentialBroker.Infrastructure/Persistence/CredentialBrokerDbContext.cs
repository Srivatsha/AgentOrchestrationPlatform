// File: CredentialBrokerDbContext.cs
// A deliberately narrow DbContext, mapped only to the four tables this component actually
// touches across three schemas it does not own (execution.RunHistory, registry.
// CredentialScopeDeclarations, tenancy.TenantQuotas - all read-only here) plus the one table
// it does own and writes to (security.CredentialAuditLog, insert-only). No migrations are
// generated from this project - every one of these tables already exists for real, applied by
// build-data-model-migrations; this context only describes their shape to EF Core.

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence;

using AgentPlatform.CredentialBroker.Infrastructure.Persistence.Entities;

using Microsoft.EntityFrameworkCore;

/// <summary>
/// Narrow EF Core context over the four tables the Credential Broker reads or writes.
/// </summary>
public sealed class CredentialBrokerDbContext : DbContext
{
    /// <summary>
    /// Creates the context with connection/provider options supplied by the consuming host's
    /// DI container.
    /// </summary>
    /// <param name="options">The configured <see cref="DbContextOptions{TContext}"/>.</param>
    public CredentialBrokerDbContext(DbContextOptions<CredentialBrokerDbContext> options)
        : base(options)
    {
    }

    /// <summary>Read-only view of <c>execution.RunHistory</c>.</summary>
    public DbSet<RunHistoryRecord> RunHistory => Set<RunHistoryRecord>();

    /// <summary>Read-only view of <c>registry.CredentialScopeDeclarations</c>.</summary>
    public DbSet<CredentialScopeDeclarationRecord> CredentialScopeDeclarations => Set<CredentialScopeDeclarationRecord>();

    /// <summary>Read-only view of <c>tenancy.TenantQuotas</c>.</summary>
    public DbSet<TenantQuotaRecord> TenantQuotas => Set<TenantQuotaRecord>();

    /// <summary>Insert-only view of this component's own <c>security.CredentialAuditLog</c>.</summary>
    public DbSet<CredentialAuditLogRecord> CredentialAuditLog => Set<CredentialAuditLogRecord>();

    /// <summary>This component's own <c>security.CredentialLeases</c> (migration 0049): the record of every issued credential.</summary>
    public DbSet<CredentialLeaseRecord> CredentialLeases => Set<CredentialLeaseRecord>();

    /// <summary>Read-only view of <c>tenancy.ServiceAccounts</c> (migration 0040).</summary>
    public DbSet<ServiceAccountRecord> ServiceAccounts => Set<ServiceAccountRecord>();

    /// <summary>Read-only view of <c>tenancy.ServiceAccountPermissions</c> (migration 0040).</summary>
    public DbSet<ServiceAccountPermissionRecord> ServiceAccountPermissions => Set<ServiceAccountPermissionRecord>();

    /// <summary>
    /// Maps all entities onto their real, already-migrated tables (the four original ones, plus the lease record and the two service-principal tables).
    /// </summary>
    /// <param name="modelBuilder">The EF Core model builder.</param>
    /// <remarks>
    /// Steps:
    /// 1. Map RunHistoryRecord onto execution.RunHistory, keyed by RunId, matching the real
    ///    table's PRIMARY KEY - ValueGeneratedNever because this component never inserts a run,
    ///    only reads one that Workflow Registry/Runner-Executor already created.
    /// 2. Map CredentialScopeDeclarationRecord onto registry.CredentialScopeDeclarations, keyed
    ///    by its real composite primary key (WorkflowVersionId, TargetType, ScopeName).
    /// 3. Map TenantQuotaRecord onto tenancy.TenantQuotas, keyed by TenantId.
    /// 4. Map CredentialAuditLogRecord onto security.CredentialAuditLog, keyed by AuditId with
    ///    a client-generated default (Guid.NewGuid(), not the database's own NEWID() default)
    ///    so EfCredentialAuditLogger can log the id it just wrote without a round-trip - and
    ///    because the DENY UPDATE grant on this table means EF's normal "insert then reload
    ///    server-generated defaults" round-trip is exactly the kind of extra database call this
    ///    narrow, insert-only context should not need to make.
    /// </remarks>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RunHistoryRecord>(entity =>
        {
            entity.ToTable("RunHistory", schema: "execution");
            entity.HasKey(r => r.RunId);
            entity.Property(r => r.RunId).ValueGeneratedNever();
        });

        modelBuilder.Entity<CredentialScopeDeclarationRecord>(entity =>
        {
            entity.ToTable("CredentialScopeDeclarations", schema: "registry");
            entity.HasKey(r => new { r.WorkflowVersionId, r.TargetType, r.ScopeName });
        });

        modelBuilder.Entity<TenantQuotaRecord>(entity =>
        {
            entity.ToTable("TenantQuotas", schema: "tenancy");
            entity.HasKey(r => r.TenantId);
            entity.Property(r => r.TenantId).ValueGeneratedNever();
        });

        modelBuilder.Entity<CredentialAuditLogRecord>(entity =>
        {
            entity.ToTable("CredentialAuditLog", schema: "security");
            entity.HasKey(r => r.AuditId);
            entity.Property(r => r.AuditId).ValueGeneratedNever();
            // Column lengths mirrored from data-model-specification.md §4.5 - EF Core does not
            // enforce these against an already-migrated table on its own (this project has no
            // migrations of its own), but declaring them here means a future schema drift shows
            // up as a scaffolding mismatch instead of silent truncation risk. The real guard
            // against a truncation failure is EfCredentialAuditLogger's own defensive Truncate
            // call - see that file's header for the real bug this documents.
            entity.Property(r => r.TargetType).HasMaxLength(50);
            entity.Property(r => r.ScopeName).HasMaxLength(100);
            entity.Property(r => r.Decision).HasMaxLength(10);
            entity.Property(r => r.Reason).HasMaxLength(200);
        });

        modelBuilder.Entity<CredentialLeaseRecord>(entity =>
        {
            entity.ToTable("CredentialLeases", schema: "security");
            entity.HasKey(r => r.LeaseId);
            entity.Property(r => r.LeaseId).ValueGeneratedNever();
            entity.Property(r => r.TargetType).HasMaxLength(50);
            entity.Property(r => r.ScopeName).HasMaxLength(100);
            entity.Property(r => r.BackendLeaseId).HasMaxLength(400);
            entity.Property(r => r.IssuedToClientId).HasMaxLength(128);
        });

        modelBuilder.Entity<ServiceAccountRecord>(entity =>
        {
            entity.ToTable("ServiceAccounts", schema: "tenancy");
            entity.HasKey(r => r.ServiceAccountId);
            entity.Property(r => r.ServiceAccountId).ValueGeneratedNever();
        });

        modelBuilder.Entity<ServiceAccountPermissionRecord>(entity =>
        {
            entity.ToTable("ServiceAccountPermissions", schema: "tenancy");
            entity.HasKey(r => new { r.ServiceAccountId, r.PermissionCode });
        });
    }
}
