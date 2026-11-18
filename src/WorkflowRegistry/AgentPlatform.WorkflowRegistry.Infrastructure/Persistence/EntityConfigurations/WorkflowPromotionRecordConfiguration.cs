// File: WorkflowPromotionRecordConfiguration.cs
// Maps onto the real, already-migrated registry.WorkflowPromotions table
// (build-data-model-migrations, 0003_Registry.sql) - composite primary key, matching the
// table's own PRIMARY KEY (WorkflowId, Environment).

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.EntityConfigurations;

/// <summary>Maps <see cref="WorkflowPromotionRecord"/> to <c>registry.WorkflowPromotions</c>.</summary>
public sealed class WorkflowPromotionRecordConfiguration : IEntityTypeConfiguration<WorkflowPromotionRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="WorkflowPromotionRecord"/>.</param>
    public void Configure(EntityTypeBuilder<WorkflowPromotionRecord> builder)
    {
        builder.ToTable("WorkflowPromotions", "registry");
        builder.HasKey(x => new { x.WorkflowId, x.Environment });

        builder.Property(x => x.Environment).HasMaxLength(20).IsRequired();
        builder.Property(x => x.PromotedAt).IsRequired();
    }
}
