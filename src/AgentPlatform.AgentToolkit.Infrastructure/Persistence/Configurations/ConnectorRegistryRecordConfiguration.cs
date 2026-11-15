// File: ConnectorRegistryRecordConfiguration.cs
// EF Core fluent configuration mapping ConnectorRegistryRecord onto the real, already-migrated
// connectors.ConnectorRegistry table (built by build-data-model-migrations) - this component
// takes zero ownership of the schema itself (no EF Core migration is generated or applied by
// this project; the table already exists on .\SRI/AgentPlatformDev).

using AgentPlatform.AgentToolkit.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentPlatform.AgentToolkit.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="ConnectorRegistryRecord"/> to connectors.ConnectorRegistry.</summary>
public sealed class ConnectorRegistryRecordConfiguration : IEntityTypeConfiguration<ConnectorRegistryRecord>
{
    /// <summary>
    /// Configures the table name, schema, key, column widths (matching the DDL exactly), and
    /// the one-to-many relationship to <see cref="ConnectorCapabilityRecord"/>.
    /// </summary>
    /// <param name="builder">The EF Core entity type builder for <see cref="ConnectorRegistryRecord"/>.</param>
    public void Configure(EntityTypeBuilder<ConnectorRegistryRecord> builder)
    {
        builder.ToTable("ConnectorRegistry", schema: "connectors");
        builder.HasKey(c => c.ConnectorId);
        builder.Property(c => c.ConnectorType).HasMaxLength(100).IsRequired();
        builder.Property(c => c.DisplayName).HasMaxLength(200).IsRequired();
        builder.Property(c => c.Version).HasMaxLength(50).IsRequired();
        builder.Property(c => c.EngineType).HasMaxLength(50).IsRequired();
        builder.Property(c => c.Source).HasMaxLength(20).IsRequired();
        builder.Property(c => c.TenantId);
        builder.HasIndex(c => c.ConnectorType).IsUnique();

        builder.HasMany(c => c.Capabilities)
            .WithOne(cap => cap.Connector)
            .HasForeignKey(cap => cap.ConnectorId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
