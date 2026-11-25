// File: TriggerRecordConfiguration.cs
// Maps onto the real, already-migrated registry.Triggers table (build-data-model-migrations,
// 0003_Registry.sql). No IHasTenant here - see TriggerRecord.cs / WorkflowVersionRecord.cs's
// headers for why this table is deliberately not part of the reflection-based global tenant
// filter.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.EntityConfigurations;

/// <summary>Maps <see cref="TriggerRecord"/> to <c>registry.Triggers</c>.</summary>
public sealed class TriggerRecordConfiguration : IEntityTypeConfiguration<TriggerRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="TriggerRecord"/>.</param>
    public void Configure(EntityTypeBuilder<TriggerRecord> builder)
    {
        builder.ToTable("Triggers", "registry");
        builder.HasKey(x => x.TriggerId);

        builder.Property(x => x.TriggerType).HasMaxLength(30).IsRequired();
        builder.Property(x => x.ConfigJson).IsRequired();

        builder.HasIndex(x => x.WorkflowId).HasDatabaseName("IX_Triggers_Workflow");

        // Soft delete (migration 0060): a deleted trigger is invisible to every read through this context (admin list, scheduler, webhook route, queue worker).
        builder.HasQueryFilter(x => x.DeletedAt == null);
    }
}
