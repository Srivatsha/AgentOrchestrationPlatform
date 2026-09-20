// File: IsolationTestDbContext.cs
// The real DbContext the isolation test runs against a real SQL Server database. It exercises
// this library's actual ApplyTenantFilters extension exactly the way a consuming service's own
// DbContext would - which is the whole point of the isolation test: prove the library's own
// mechanism, not a hand-rolled substitute for it.
//
// It implements IHasTenantContextAccessor and its DbContextOptionsBuilder usage calls
// UseTenantAwareModelCaching() (see the callers in TenantIsolationTests) - both are the
// documented, required companion steps to ApplyTenantFilters, per
// TenantAwareModelCacheKeyFactory's file header. Omitting either one reproduces the exact
// cross-tenant leak this chunk's isolation test caught during development: without them, EF
// Core freezes whichever tenant's request happens to build the model first and serves that
// tenant's data to every other tenant forever.

using Microsoft.EntityFrameworkCore;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;

namespace AgentPlatform.MultiTenancy.Tests.TestDoubles;

/// <summary>
/// Test DbContext mapping the three <c>IHasTenant</c> test entities plus one non-tenant-scoped
/// reference entity, with this library's tenant query filter applied exactly as a real
/// consuming service would apply it.
/// </summary>
public sealed class IsolationTestDbContext : DbContext, IHasTenantContextAccessor
{
    private readonly ITenantContextAccessor _accessor;

    /// <summary>
    /// Creates the context over the given options and tenant accessor.
    /// </summary>
    /// <param name="options">The EF Core options (real SQL Server connection).</param>
    /// <param name="accessor">The tenant accessor whose <c>Current</c> value scopes every query.</param>
    public IsolationTestDbContext(DbContextOptions<IsolationTestDbContext> options, ITenantContextAccessor accessor)
        : base(options)
    {
        _accessor = accessor;
    }

    /// <inheritdoc />
    public ITenantContextAccessor TenantContextAccessor => _accessor;

    /// <summary>Tenant-scoped test table #1.</summary>
    public DbSet<TestWorkflowDefinition> WorkflowDefinitions => Set<TestWorkflowDefinition>();

    /// <summary>Tenant-scoped test table #2.</summary>
    public DbSet<TestRunHistory> RunHistories => Set<TestRunHistory>();

    /// <summary>Tenant-scoped test table #3.</summary>
    public DbSet<TestCredentialLease> CredentialLeases => Set<TestCredentialLease>();

    /// <summary>Deliberately non-tenant-scoped reference table.</summary>
    public DbSet<TestGlobalRefValue> GlobalRefValues => Set<TestGlobalRefValue>();

    /// <summary>
    /// Configures the three tenant-scoped entities' TenantId conversion, then applies this
    /// library's global tenant filter exactly the way a real consuming service's DbContext
    /// would - the one line this chunk's Deliverables require.
    /// </summary>
    /// <param name="modelBuilder">The EF Core model builder.</param>
    /// <remarks>
    /// Steps:
    /// 1. Configure each entity's TenantId value-object &lt;-&gt; Guid conversion (EF Core has
    ///    no built-in knowledge of the TenantId record struct).
    /// 2. Call ApplyTenantFilters once, after every entity is configured, exactly as documented -
    ///    this is the single line consuming services are expected to add.
    /// </remarks>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TestWorkflowDefinition>(e => e.Property(x => x.TenantId).HasConversion(TenantIdConverter.Instance));
        modelBuilder.Entity<TestRunHistory>(e => e.Property(x => x.TenantId).HasConversion(TenantIdConverter.Instance));
        modelBuilder.Entity<TestCredentialLease>(e => e.Property(x => x.TenantId).HasConversion(TenantIdConverter.Instance));
        modelBuilder.Entity<TestGlobalRefValue>();

        modelBuilder.ApplyTenantFilters(_accessor);
    }
}
