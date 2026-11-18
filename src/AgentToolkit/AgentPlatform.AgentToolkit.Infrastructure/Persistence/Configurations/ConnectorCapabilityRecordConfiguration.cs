// File: ConnectorCapabilityRecordConfiguration.cs
// EF Core fluent configuration mapping ConnectorCapabilityRecord onto the real, already-migrated
// connectors.ConnectorCapabilities table.

using AgentPlatform.AgentToolkit.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentPlatform.AgentToolkit.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="ConnectorCapabilityRecord"/> to connectors.ConnectorCapabilities.</summary>
public sealed class ConnectorCapabilityRecordConfiguration : IEntityTypeConfiguration<ConnectorCapabilityRecord>
{
    /// <summary>Configures the table name, schema, and composite primary key matching the DDL exactly.</summary>
    /// <param name="builder">The EF Core entity type builder for <see cref="ConnectorCapabilityRecord"/>.</param>
    public void Configure(EntityTypeBuilder<ConnectorCapabilityRecord> builder)
    {
        builder.ToTable("ConnectorCapabilities", schema: "connectors");
        builder.HasKey(c => new { c.ConnectorId, c.Capability });
        builder.Property(c => c.Capability).HasMaxLength(50).IsRequired();
    }
}
