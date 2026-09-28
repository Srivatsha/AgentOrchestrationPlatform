// File: WebApiGatewayDbContext.cs
// The single EF Core DbContext for every execution.* table this component owns (per
// component-technical-specification.md §14: "RunHistory ... Owned by: Web API / Run dispatch").
// Wires the real Multi-Tenancy library's global query filter + tenant-aware model caching,
// exactly like every other Tier 2 component's own DbContext (WorkflowRegistryDbContext,
// CredentialBrokerDbContext) - never a locally reimplemented equivalent, per this chunk's own
// dispatch brief.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Configurations;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence;

/// <summary>EF Core context for every table this component owns under the <c>execution</c> schema.</summary>
public sealed class WebApiGatewayDbContext : DbContext, IHasTenantContextAccessor
{
    /// <inheritdoc />
    public ITenantContextAccessor TenantContextAccessor { get; }

    /// <summary><c>execution.RunHistory</c>.</summary>
    public DbSet<WorkflowRunRecord> WorkflowRuns => Set<WorkflowRunRecord>();

    /// <summary>
    /// <c>execution.IdempotencyKeys</c>.
    /// </summary>
    public DbSet<IdempotencyKeyRecord> IdempotencyKeys => Set<IdempotencyKeyRecord>();

    /// <summary>
    /// Creates the context, capturing the ambient tenant accessor both for
    /// <see cref="IHasTenantContextAccessor"/> (required by
    /// <c>TenantAwareModelCachingExtensions.UseTenantAwareModelCaching</c>) and to build the
    /// global query filter in <see cref="OnModelCreating"/>.
    /// </summary>
    /// <param name="options">EF Core context options, configured with <c>UseSqlServer</c> and
    /// <c>UseTenantAwareModelCaching</c> at the composition root.</param>
    /// <param name="tenantContextAccessor">The ambient tenant accessor.</param>
    public WebApiGatewayDbContext(DbContextOptions<WebApiGatewayDbContext> options, ITenantContextAccessor tenantContextAccessor)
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
    /// 1. Apply every IEntityTypeConfiguration in this assembly (one per execution.* table this
    ///    component owns).
    /// 2. Call ApplyTenantFilters, which walks the now-configured model for every IHasTenant
    ///    entity type (here: WorkflowRunRecord, IdempotencyKeyRecord - both carry TenantId
    ///    directly) and attaches the real Multi-Tenancy library's global query filter to it.
    ///    RunInputRecord/RunOutputRecord carry no TenantId of their own and are reached only via
    ///    WorkflowRunRecord's navigation properties, so they need no filter of their own - the
    ///    same "resolve through the tenant-filtered parent" pattern documented on
    ///    WorkflowRunRecord.cs.
    /// </remarks>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfiguration(new WorkflowRunRecordConfiguration());
        modelBuilder.ApplyConfiguration(new RunInputRecordConfiguration());
        modelBuilder.ApplyConfiguration(new RunOutputRecordConfiguration());
        modelBuilder.ApplyConfiguration(new IdempotencyKeyRecordConfiguration());

        modelBuilder.ApplyTenantFilters(TenantContextAccessor);
    }
}
