// File: PromotionHistoryRecordConfiguration.cs
// Maps onto the real, already-migrated registry.PromotionHistory table
// (build-data-model-migrations, 0003_Registry.sql). UPDATE/DELETE are denied to the application
// role at the database level (0011_SecurityGrants_AppRole.sql) - this configuration adds no
// EF-level enforcement of that on top, since the DB grant is already the real, unbypassable
// guard for this specific rule.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.EntityConfigurations;

/// <summary>Maps <see cref="PromotionHistoryRecord"/> to <c>registry.PromotionHistory</c>.</summary>
public sealed class PromotionHistoryRecordConfiguration : IEntityTypeConfiguration<PromotionHistoryRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="PromotionHistoryRecord"/>.</param>
    public void Configure(EntityTypeBuilder<PromotionHistoryRecord> builder)
    {
        builder.ToTable("PromotionHistory", "registry");
        builder.HasKey(x => x.PromotionHistoryId);

        builder.Property(x => x.Environment).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Action).HasMaxLength(10).IsRequired();
        builder.Property(x => x.PerformedAt).IsRequired();

        builder.HasIndex(x => new { x.WorkflowId, x.Environment, x.PerformedAt }).HasDatabaseName("IX_PromotionHistory_Workflow");
    }
}
