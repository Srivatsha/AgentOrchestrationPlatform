// File: WorkflowRegistryDbContext.cs
// The single EF Core DbContext for every registry.* table this component owns. Two things live
// here that are load-bearing for this chunk's Definition of Done, not incidental EF Core
// plumbing:
//
// 1. Tenant isolation for child tables. Only registry.WorkflowDefinitions (via
//    WorkflowDefinitionRecord) and registry.TenantPromotionPolicy actually carry a TenantId
//    column, per the normalized schema in data-model-specification.md §4.2 - every other table
//    (WorkflowVersions, WorkflowPromotions, PromotionHistory, CredentialScopeDeclarations,
//    Triggers) is tenant-scoped only transitively, through WorkflowId -> WorkflowDefinitions.
//    AgentPlatform.MultiTenancy's TenantQueryFilterExtensions.ApplyTenantFilters works by
//    reflection over IHasTenant, so it can only ever protect the two tables that actually
//    implement it - it has no mechanism for a filter keyed on a joined parent's TenantId. This is
//    the "public interface makes it awkward" case this chunk's briefing asked to have flagged
//    rather than silently worked around: the fix here is a documented, consistent access
//    pattern (every repository method resolves the WorkflowDefinitionRecord - which IS globally
//    filtered - before ever touching a child table by WorkflowId), not a second, hand-rolled
//    tenant-filtering mechanism duplicating what the library already does for the one table it
//    can reach.
//
// 2. The promoted-version immutability guard. SaveChangesAsync is overridden to inspect the
//    change tracker for any WorkflowVersionRecord whose GraphDocument property is modified while
//    its ORIGINAL (pre-change) Status was not 'Draft', and throws PromotedVersionImmutableException
//    before a single statement reaches SQL Server. This is this chunk's Definition of Done, read
//    literally: "this service must refuse the request itself, first" - the database's own
//    INSTEAD OF UPDATE trigger (0010_Integrity_ImmutabilityTrigger.sql) remains the backstop for
//    anything that reaches the database some other way, never the primary guard.

using Microsoft.EntityFrameworkCore;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.EntityConfigurations;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

/// <summary>EF Core context for every table this component owns under the <c>registry</c> schema.</summary>
public sealed class WorkflowRegistryDbContext : DbContext, IHasTenantContextAccessor
{
    /// <inheritdoc />
    public ITenantContextAccessor TenantContextAccessor { get; }

    /// <summary><c>registry.WorkflowDefinitions</c>.</summary>
    public DbSet<WorkflowDefinitionRecord> WorkflowDefinitions => Set<WorkflowDefinitionRecord>();

    /// <summary>
    /// The workflows that still exist as far as any caller can tell: every read and write resolves
    /// through this, so a deleted workflow behaves exactly like one that was never there. Not a
    /// second global query filter because EF Core allows one per entity and the tenant filter
    /// (<see cref="OnModelCreating"/>) already holds it; this composes on top of that filter.
    /// </summary>
    public IQueryable<WorkflowDefinitionRecord> ActiveWorkflowDefinitions => WorkflowDefinitions.Where(d => d.DeletedAt == null);

    /// <summary><c>registry.WorkflowVersions</c>.</summary>
    public DbSet<WorkflowVersionRecord> WorkflowVersions => Set<WorkflowVersionRecord>();

    /// <summary><c>registry.WorkflowPromotions</c>.</summary>
    public DbSet<WorkflowPromotionRecord> WorkflowPromotions => Set<WorkflowPromotionRecord>();

    /// <summary><c>registry.PromotionHistory</c>.</summary>
    public DbSet<PromotionHistoryRecord> PromotionHistory => Set<PromotionHistoryRecord>();

    /// <summary><c>registry.CredentialScopeDeclarations</c>.</summary>
    public DbSet<CredentialScopeDeclarationRecord> CredentialScopeDeclarations => Set<CredentialScopeDeclarationRecord>();

    /// <summary><c>registry.Triggers</c>.</summary>
    public DbSet<TriggerRecord> Triggers => Set<TriggerRecord>();

    /// <summary><c>registry.AllowedCredentialScopes</c>.</summary>
    public DbSet<AllowedCredentialScopeRecord> AllowedCredentialScopes => Set<AllowedCredentialScopeRecord>();

    /// <summary><c>registry.TriggerFireLog</c>.</summary>
    public DbSet<TriggerFireLogRecord> TriggerFireLog => Set<TriggerFireLogRecord>();

    /// <summary><c>registry.TenantPromotionPolicy</c>.</summary>
    public DbSet<TenantPromotionPolicyRecord> TenantPromotionPolicies => Set<TenantPromotionPolicyRecord>();

    /// <summary>Read-only <c>tenancy.Users</c> projection, used only to resolve display names.</summary>
    public DbSet<UserDisplayRecord> UserDisplayNames => Set<UserDisplayRecord>();

    /// <summary>
    /// Creates the context, capturing the ambient tenant accessor both for
    /// <see cref="IHasTenantContextAccessor"/> (required by
    /// <c>TenantAwareModelCachingExtensions.UseTenantAwareModelCaching</c>) and to build the
    /// global query filter in <see cref="OnModelCreating"/>.
    /// </summary>
    /// <param name="options">EF Core context options, configured with <c>UseSqlServer</c> and
    /// <c>UseTenantAwareModelCaching</c> at the composition root.</param>
    /// <param name="tenantContextAccessor">The ambient tenant accessor.</param>
    public WorkflowRegistryDbContext(DbContextOptions<WorkflowRegistryDbContext> options, ITenantContextAccessor tenantContextAccessor)
        : base(options)
    {
        TenantContextAccessor = tenantContextAccessor;
    }

    /// <summary>
    /// Applies every entity configuration and the Multi-Tenancy library's global tenant filter.
    /// </summary>
    /// <param name="modelBuilder">The model builder EF Core provides.</param>
    /// <remarks>
    /// Steps:
    /// 1. Apply every IEntityTypeConfiguration in this assembly (one per registry.* table).
    /// 2. Call ApplyTenantFilters, which walks the now-configured model for every IHasTenant
    ///    entity type (here: WorkflowDefinitionRecord, TenantPromotionPolicyRecord) and attaches
    ///    the real Multi-Tenancy library's global query filter to it - never a
    ///    locally-reimplemented equivalent.
    /// </remarks>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfiguration(new WorkflowDefinitionRecordConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowVersionRecordConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowPromotionRecordConfiguration());
        modelBuilder.ApplyConfiguration(new PromotionHistoryRecordConfiguration());
        modelBuilder.ApplyConfiguration(new CredentialScopeDeclarationRecordConfiguration());
        modelBuilder.ApplyConfiguration(new AllowedCredentialScopeRecordConfiguration());
        modelBuilder.ApplyConfiguration(new TriggerRecordConfiguration());
        modelBuilder.ApplyConfiguration(new TriggerFireLogRecordConfiguration());
        modelBuilder.ApplyConfiguration(new TenantPromotionPolicyRecordConfiguration());

        // Keyless, read-only view onto the global tenancy.Users table (never written by this component).
        modelBuilder.Entity<UserDisplayRecord>(b =>
        {
            b.HasNoKey();
            b.ToView("Users", "tenancy");
            b.Property(x => x.UserId).HasColumnName("UserId");
            b.Property(x => x.DisplayName).HasColumnName("DisplayName");
        });

        modelBuilder.ApplyTenantFilters(TenantContextAccessor);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Before delegating to the base implementation, scan the change tracker for every
    ///    tracked WorkflowVersionRecord.
    /// 2. For each one whose GraphDocument property is modified, read its ORIGINAL Status value
    ///    (the value the row had when it was loaded, not whatever it's being changed to in this
    ///    same call) - this is deliberately the original value, since a hypothetical
    ///    Draft-to-Promoted-plus-content-edit in a single SaveChanges call must still be caught.
    /// 3. If that original Status was not 'Draft', throw PromotedVersionImmutableException before
    ///    calling the base SaveChangesAsync - no statement is sent to SQL Server for this change.
    /// 4. Otherwise, proceed exactly as EF Core normally would.
    /// </remarks>
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var entry in ChangeTracker.Entries<WorkflowVersionRecord>())
        {
            var graphDocumentModified = entry.Property(x => x.GraphDocument).IsModified;
            if (!graphDocumentModified)
            {
                continue;
            }

            var originalStatus = entry.OriginalValues.GetValue<string>(nameof(WorkflowVersionRecord.Status));
            if (!string.Equals(originalStatus, "Draft", StringComparison.Ordinal))
            {
                var versionId = new Domain.ValueObjects.WorkflowVersionId(entry.Entity.WorkflowVersionId);
                var status = Domain.Enums.WorkflowVersionStatusExtensions.ParseCode(originalStatus);
                throw new PromotedVersionImmutableException(versionId, status);
            }
        }

        return await base.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
