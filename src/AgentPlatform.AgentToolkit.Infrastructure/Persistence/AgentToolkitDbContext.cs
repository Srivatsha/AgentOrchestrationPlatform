// File: AgentToolkitDbContext.cs
// The one EF Core DbContext this component owns, scoped narrowly to the connectors schema this
// chunk is responsible for (data-model-specification.md §2's "one owning service per table").
// This context never touches any other schema (registry/tenancy/execution/...) - a future
// reviewer can confirm that by reading this file alone.

using AgentPlatform.AgentToolkit.Infrastructure.Persistence.Configurations;
using AgentPlatform.AgentToolkit.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.AgentToolkit.Infrastructure.Persistence;

/// <summary>EF Core context for the connectors schema: ConnectorRegistry and ConnectorCapabilities.</summary>
public sealed class AgentToolkitDbContext : DbContext
{
    /// <summary>Constructs the context with EF Core's standard options pattern (connection string/provider supplied by the consuming host at DI registration time).</summary>
    /// <param name="options">EF Core context options, configured by the consuming host.</param>
    public AgentToolkitDbContext(DbContextOptions<AgentToolkitDbContext> options) : base(options)
    {
    }

    /// <summary>The connectors.ConnectorRegistry table.</summary>
    public DbSet<ConnectorRegistryRecord> ConnectorRegistry => Set<ConnectorRegistryRecord>();

    /// <summary>The connectors.ConnectorCapabilities table.</summary>
    public DbSet<ConnectorCapabilityRecord> ConnectorCapabilities => Set<ConnectorCapabilityRecord>();

    /// <summary>The connectors.ConnectorOperations table (read-only here).</summary>
    public DbSet<ConnectorOperationRecord> ConnectorOperations => Set<ConnectorOperationRecord>();

    /// <summary>Applies this component's entity configurations.</summary>
    /// <param name="modelBuilder">The EF Core model builder.</param>
    /// <remarks>
    /// Steps:
    /// 1. Apply <see cref="ConnectorRegistryRecordConfiguration"/> and
    ///    <see cref="ConnectorCapabilityRecordConfiguration"/>, which map onto the real tables
    ///    build-data-model-migrations already created — this context creates no schema of its
    ///    own and runs no EF Core migrations.
    /// </remarks>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new ConnectorRegistryRecordConfiguration());
        modelBuilder.ApplyConfiguration(new ConnectorCapabilityRecordConfiguration());
        modelBuilder.ApplyConfiguration(new ConnectorOperationRecordConfiguration());
    }
}
