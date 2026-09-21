// File: TriggerFireLogRecordConfiguration.cs
// Maps onto registry.TriggerFireLog (0012_Registry_WorkflowRegistryExtensions.sql, this
// component's own addition). The composite primary key IS the idempotency mechanism - see
// IdempotentTriggerFireLedger.cs for how a PK-violation exception becomes "already fired."

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.EntityConfigurations;

/// <summary>Maps <see cref="TriggerFireLogRecord"/> to <c>registry.TriggerFireLog</c>.</summary>
public sealed class TriggerFireLogRecordConfiguration : IEntityTypeConfiguration<TriggerFireLogRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="TriggerFireLogRecord"/>.</param>
    public void Configure(EntityTypeBuilder<TriggerFireLogRecord> builder)
    {
        builder.ToTable("TriggerFireLog", "registry");
        builder.HasKey(x => new { x.TriggerId, x.FireKey });

        builder.Property(x => x.FireKey).HasMaxLength(100).IsRequired();
        builder.Property(x => x.FiredAt).IsRequired();
    }
}
