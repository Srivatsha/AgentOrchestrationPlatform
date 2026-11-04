// File: WebApiGatewayDbContext.cs
// The single EF Core DbContext for every execution.* table this component owns (per
// component-technical-specification.md §14: "RunHistory ... Owned by: Web API / Run dispatch").
// Wires the real Multi-Tenancy library's global query filter + tenant-aware model caching,
// exactly like every other Tier 2 component's own DbContext (WorkflowRegistryDbContext,
// CredentialBrokerDbContext) - never a locally reimplemented equivalent, per this chunk's own
// dispatch brief.
//
// BROADENED 2026-11-01: this context now also owns every studio.* table
// (0020_Studio_ChatSchemaAndTables.sql), backing Workflow Studio's AI chat session persistence
// (the user's own request: "store all conversations/sessions, per user, per project... can be
// shared to different team members"). This is a deliberate decision to reuse this SAME DbContext/
// connection rather than stand up a second one - both execution.* and studio.* live in the same
// physical database this component already owns, and ChatSessionRecord needs the identical
// IHasTenant + ApplyTenantFilters treatment WorkflowRunRecord already gets, so a second context
// would duplicate that wiring for no isolation benefit.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Configurations;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence;

/// <summary>EF Core context for every table this component owns under the <c>execution</c> and <c>studio</c> schemas.</summary>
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

    /// <summary><c>studio.ChatSessions</c> - the root-of-context table for Workflow Studio chat session persistence. See this file's own header for why it lives on this same context.</summary>
    public DbSet<ChatSessionRecord> ChatSessions => Set<ChatSessionRecord>();

    /// <summary><c>studio.ChatMessages</c> - reached only via <see cref="ChatSessionRecord.Messages"/> or a SessionId-scoped query issued after the owning session has already passed the tenant filter, never independently.</summary>
    public DbSet<ChatMessageRecord> ChatMessages => Set<ChatMessageRecord>();

    /// <summary><c>studio.ChatSessionShares</c> - the M:N associative rows backing session sharing.</summary>
    public DbSet<ChatSessionShareRecord> ChatSessionShares => Set<ChatSessionShareRecord>();

    /// <summary><c>studio.WorkflowLayouts</c> - per-workflow canvas node positions, kept out of the versioned graph document on purpose (see 0021_Studio_WorkflowLayoutsSchemaAndTable.sql).</summary>
    public DbSet<WorkflowLayoutRecord> WorkflowLayouts => Set<WorkflowLayoutRecord>();

    /// <summary><c>studio.WorkflowComments</c> - threaded review comments per workflow/node (0026); kept out of the versioned graph for the same reason as layouts.</summary>
    public DbSet<WorkflowCommentRecord> WorkflowComments => Set<WorkflowCommentRecord>();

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
    /// 1. Apply every IEntityTypeConfiguration in this assembly (one per execution.*/studio.*
    ///    table this component owns).
    /// 2. Call ApplyTenantFilters, which walks the now-configured model for every IHasTenant
    ///    entity type (here: WorkflowRunRecord, IdempotencyKeyRecord, and now ChatSessionRecord -
    ///    all three carry TenantId directly) and attaches the real Multi-Tenancy library's global
    ///    query filter to it. RunInputRecord/RunOutputRecord/ChatMessageRecord/
    ///    ChatSessionShareRecord carry no TenantId of their own and are reached only via their
    ///    owning parent's navigation properties, so they need no filter of their own - the same
    ///    "resolve through the tenant-filtered parent" pattern documented on WorkflowRunRecord.cs
    ///    and ChatSessionRecord.cs.
    /// </remarks>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfiguration(new WorkflowRunRecordConfiguration());
        modelBuilder.ApplyConfiguration(new RunInputRecordConfiguration());
        modelBuilder.ApplyConfiguration(new RunOutputRecordConfiguration());
        modelBuilder.ApplyConfiguration(new IdempotencyKeyRecordConfiguration());
        modelBuilder.ApplyConfiguration(new ChatSessionRecordConfiguration());
        modelBuilder.ApplyConfiguration(new ChatMessageRecordConfiguration());
        modelBuilder.ApplyConfiguration(new ChatSessionShareRecordConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowLayoutRecordConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowCommentRecordConfiguration());

        modelBuilder.ApplyTenantFilters(TenantContextAccessor);
    }
}
