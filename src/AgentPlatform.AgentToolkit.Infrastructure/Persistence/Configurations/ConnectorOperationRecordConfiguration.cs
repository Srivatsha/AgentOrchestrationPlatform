// File: ConnectorOperationRecordConfiguration.cs
// EF Core fluent mapping of ConnectorOperationRecord onto the migrated connectors.ConnectorOperations table
// (migration 0044). No EF migration is generated; the table is owned by the DbUp scripts.

using AgentPlatform.AgentToolkit.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentPlatform.AgentToolkit.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="ConnectorOperationRecord"/> to connectors.ConnectorOperations.</summary>
public sealed class ConnectorOperationRecordConfiguration : IEntityTypeConfiguration<ConnectorOperationRecord>
{
    /// <summary>Configures table, key and column widths to match the DDL.</summary>
    /// <param name="builder">The EF Core entity type builder.</param>
    public void Configure(EntityTypeBuilder<ConnectorOperationRecord> builder)
    {
        builder.ToTable("ConnectorOperations", schema: "connectors");
        builder.HasKey(o => o.OperationId);
        builder.Property(o => o.ConnectorType).HasMaxLength(100).IsRequired();
        builder.Property(o => o.OperationKey).HasMaxLength(100).IsRequired();
        builder.Property(o => o.DisplayName).HasMaxLength(200).IsRequired();
        builder.Property(o => o.Category).HasMaxLength(100).IsRequired();
        builder.Property(o => o.Description).HasMaxLength(2000).IsRequired();
        builder.Property(o => o.InputSchema).IsRequired();
        builder.Property(o => o.OutputSchema).IsRequired();
        builder.Property(o => o.SideEffect).HasMaxLength(10).IsRequired();
        builder.Property(o => o.CredentialScopeHint).HasMaxLength(200);
        builder.Property(o => o.Risk).HasMaxLength(10).IsRequired();
        builder.Property(o => o.Status).HasMaxLength(10).IsRequired();
        builder.Property(o => o.MinConnectorVersion).HasMaxLength(50).IsRequired();
        builder.Property(o => o.SortOrder);
        builder.Property(o => o.IsInternal).IsRequired();
        builder.Property(o => o.SchemaVersion).IsRequired();
        builder.Property(o => o.Source).HasMaxLength(20).IsRequired();
        builder.HasIndex(o => new { o.ConnectorType, o.OperationKey }).IsUnique();
    }
}
