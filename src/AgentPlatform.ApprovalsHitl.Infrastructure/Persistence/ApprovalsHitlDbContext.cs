// File: ApprovalsHitlDbContext.cs
// The single EF Core DbContext for this component, shared between the request-scoped Api host and
// the ambient-tenant-free SLA-monitor Worker host (the same two-host, one-DbContext-type pattern
// build-workflow-registry's WorkflowRegistryDbContext already established).
//
// TENANT ISOLATION FOR A CHILD TABLE WITH NO TenantId COLUMN OF ITS OWN. Per
// component-technical-specification.md §12's "Known limitation" note, this chunk's own dispatch
// brief named it directly: hitl.ApprovalTasks (and NotificationLog/SlaEscalations hanging off it)
// carry no TenantId column - they link to a tenant only transitively via RunId ->
// execution.RunHistory, a root-of-context table this component does not own but must read
// through. AgentPlatform.MultiTenancy's ApplyTenantFilters works by reflecting over IHasTenant, so
// it can only ever protect the one table here that actually implements it: RunHistoryRecord (see
// that file's own header). The enforced pattern - proven for real by build-workflow-registry's own
// WorkflowDefinitions/WorkflowVersions relationship, and reused here per this chunk's dispatch
// brief - is: EVERY EfApprovalTaskStore method that answers to a request-scoped (ambient-tenant)
// caller resolves the owning RunHistoryRecord through the real, filtered `RunHistory` DbSet FIRST,
// before ever touching ApprovalTasks by RunId; a miss there means either the run doesn't exist or
// belongs to a different tenant, and both cases are indistinguishable to the caller
// (ApprovalTaskNotFoundException). This is never a second, hand-rolled tenant-filtering mechanism
// duplicating what the library already does for the one table it can reach.
//
// THE ONE DELIBERATE, MARKER-COMMENTED EXCEPTION. The SLA monitor sweep is a system-level
// background job with no per-request ambient tenant at all (the same shape
// build-workflow-registry's own Trigger Scheduler Worker already established for
// EfTriggerDefinitionRepository reading registry.Triggers) - it must resolve each breached task's
// OWN tenant across every tenant, by design, to route escalation correctly. Its one read of
// RunHistory (EfApprovalTaskStore.GetOwningTenantIdAsync) therefore calls IgnoreQueryFilters()
// explicitly, marked per the grep-checked "// TENANT-ISOLATION-OVERRIDE:" convention
// build-multitenancy-library's own IgnoreQueryFiltersConventionTests already established and
// enforces repository-wide.
//
// tenancy.Users/Roles/TenantUserRoles are mapped here too, purely as read-only reference data for
// assignee resolution (EfAssigneeResolutionService) - none of them implement IHasTenant. Role
// membership is always resolved against an EXPLICIT tenantId parameter (never the ambient
// accessor), because assignee resolution is called from both shapes of caller (request-scoped and
// the tenant-free sweep) - see IAssigneeResolutionService.cs's own header for why an explicit
// parameter, not ambient filtering, is the correct mechanism for those three tables.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.EntityConfigurations;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>EF Core context for every table this component owns under the <c>hitl</c> schema, plus the tables it must read through.</summary>
public sealed class ApprovalsHitlDbContext : DbContext, IHasTenantContextAccessor
{
    /// <inheritdoc />
    public ITenantContextAccessor TenantContextAccessor { get; }

    /// <summary><c>hitl.ApprovalTasks</c> - owned by this component.</summary>
    public DbSet<ApprovalTaskRecord> ApprovalTasks => Set<ApprovalTaskRecord>();

    /// <summary><c>hitl.NotificationLog</c> - owned by this component.</summary>
    public DbSet<NotificationLogRecord> NotificationLog => Set<NotificationLogRecord>();

    /// <summary><c>hitl.SlaEscalations</c> - owned by this component.</summary>
    public DbSet<SlaEscalationRecord> SlaEscalations => Set<SlaEscalationRecord>();

    /// <summary><c>execution.RunHistory</c> - read-only, tenant-filtered parent (see this file's header).</summary>
    public DbSet<RunHistoryRecord> RunHistory => Set<RunHistoryRecord>();

    /// <summary><c>tenancy.Users</c> - read-only reference data.</summary>
    /// <summary>Read-only mapping of registry.WorkflowVersions (run to workflow, for project resolution).</summary>
    public DbSet<WorkflowVersionRefRecord> WorkflowVersions => Set<WorkflowVersionRefRecord>();

    /// <summary>Read-only, tenant-filtered mapping of registry.WorkflowDefinitions (workflow to project).</summary>
    public DbSet<WorkflowDefinitionRefRecord> WorkflowDefinitions => Set<WorkflowDefinitionRefRecord>();

    public DbSet<UserRecord> Users => Set<UserRecord>();

    /// <summary><c>tenancy.Roles</c> - read-only reference data.</summary>
    public DbSet<RoleRecord> Roles => Set<RoleRecord>();

    /// <summary><c>tenancy.TenantUserRoles</c> - read-only reference data.</summary>
    public DbSet<TenantUserRoleRecord> TenantUserRoles => Set<TenantUserRoleRecord>();

    /// <summary>
    /// Creates the context, capturing the ambient tenant accessor both for
    /// <see cref="IHasTenantContextAccessor"/> (required by
    /// <c>TenantAwareModelCachingExtensions.UseTenantAwareModelCaching</c>) and to build the
    /// global query filter in <see cref="OnModelCreating"/>.
    /// </summary>
    /// <param name="options">EF Core context options, configured with <c>UseSqlServer</c> and
    /// <c>UseTenantAwareModelCaching</c> at the composition root.</param>
    /// <param name="tenantContextAccessor">The ambient tenant accessor. The Worker host registers
    /// the same concrete type but never resolves a tenant into it - see this file's header for why
    /// that is safe as long as every RunHistory read from that host uses
    /// <c>IgnoreQueryFilters()</c>.</param>
    public ApprovalsHitlDbContext(DbContextOptions<ApprovalsHitlDbContext> options, ITenantContextAccessor tenantContextAccessor)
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
    /// 1. Apply every IEntityTypeConfiguration in this assembly.
    /// 2. Call ApplyTenantFilters, which walks the now-configured model for every IHasTenant
    ///    entity type (here: only RunHistoryRecord) and attaches the real Multi-Tenancy library's
    ///    global query filter to it - never a locally-reimplemented equivalent.
    /// </remarks>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfiguration(new ApprovalTaskRecordConfiguration());
        modelBuilder.ApplyConfiguration(new NotificationLogRecordConfiguration());
        modelBuilder.ApplyConfiguration(new SlaEscalationRecordConfiguration());
        modelBuilder.ApplyConfiguration(new RunHistoryRecordConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowVersionRefRecordConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowDefinitionRefRecordConfiguration());
        modelBuilder.ApplyConfiguration(new UserRecordConfiguration());
        modelBuilder.ApplyConfiguration(new RoleRecordConfiguration());
        modelBuilder.ApplyConfiguration(new TenantUserRoleRecordConfiguration());

        modelBuilder.ApplyTenantFilters(TenantContextAccessor);
    }
}
