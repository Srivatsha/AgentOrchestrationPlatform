// File: UnfilteredTestDbContext.cs
// A deliberately broken DbContext - maps an IHasTenant entity but never calls
// ApplyTenantFilters - used only to prove ValidateTenantFiltersApplied actually detects the gap
// it exists to catch (a developer who forgot to wire the filter in, or a newly added entity that
// was never routed through it). Never used for real reads/writes; only its built Model is
// inspected.

using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.MultiTenancy.Tests.TestDoubles;

/// <summary>
/// Maps <see cref="TestWorkflowDefinition"/> without ever calling
/// <c>TenantQueryFilterExtensions.ApplyTenantFilters</c> - the negative case for the startup
/// validation check.
/// </summary>
public sealed class UnfilteredTestDbContext : DbContext
{
    /// <summary>
    /// Creates the context over the given options.
    /// </summary>
    /// <param name="options">The EF Core options (real SQL Server connection).</param>
    public UnfilteredTestDbContext(DbContextOptions<UnfilteredTestDbContext> options)
        : base(options)
    {
    }

    /// <summary>The one IHasTenant entity mapped here, intentionally left unfiltered.</summary>
    public DbSet<TestWorkflowDefinition> WorkflowDefinitions => Set<TestWorkflowDefinition>();

    /// <summary>
    /// Configures <see cref="TestWorkflowDefinition"/>'s TenantId conversion only -
    /// <c>ApplyTenantFilters</c> is deliberately never called.
    /// </summary>
    /// <param name="modelBuilder">The EF Core model builder.</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TestWorkflowDefinition>(e => e.Property(x => x.TenantId).HasConversion(TenantIdConverter.Instance));
    }
}
