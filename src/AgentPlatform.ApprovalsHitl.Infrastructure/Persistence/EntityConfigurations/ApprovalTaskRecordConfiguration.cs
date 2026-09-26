// File: ApprovalTaskRecordConfiguration.cs
// EF Core Fluent configuration mapping ApprovalTaskRecord onto the real, already-migrated
// hitl.ApprovalTasks table (build-data-model-migrations) - column lengths/nullability mirrored
// exactly from data-model-specification.md §4.4, not generated fresh via EF migrations.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>Maps <see cref="ApprovalTaskRecord"/> to <c>hitl.ApprovalTasks</c>.</summary>
public sealed class ApprovalTaskRecordConfiguration : IEntityTypeConfiguration<ApprovalTaskRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="ApprovalTaskRecord"/>.</param>
    public void Configure(EntityTypeBuilder<ApprovalTaskRecord> builder)
    {
        builder.ToTable("ApprovalTasks", "hitl");
        builder.HasKey(x => x.ApprovalTaskId);
        builder.Property(x => x.ApprovalTaskId).ValueGeneratedNever();

        builder.Property(x => x.NodeId).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(20).IsRequired();
        builder.Property(x => x.AssigneeRule).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Decision).HasMaxLength(20);
        builder.Property(x => x.Comment).HasMaxLength(1000);

        builder.HasIndex(x => x.RunId).HasDatabaseName("IX_ApprovalTasks_Run");
        builder.HasIndex(x => new { x.Status, x.SlaDeadline }).HasDatabaseName("IX_ApprovalTasks_Pending");
    }
}
