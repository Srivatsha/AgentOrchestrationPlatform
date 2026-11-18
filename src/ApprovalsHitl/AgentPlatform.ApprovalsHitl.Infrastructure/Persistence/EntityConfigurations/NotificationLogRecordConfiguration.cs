// File: NotificationLogRecordConfiguration.cs
// EF Core Fluent configuration mapping NotificationLogRecord onto the real, already-migrated
// hitl.NotificationLog table - column lengths mirrored exactly from
// data-model-specification.md §4.4.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>Maps <see cref="NotificationLogRecord"/> to <c>hitl.NotificationLog</c>.</summary>
public sealed class NotificationLogRecordConfiguration : IEntityTypeConfiguration<NotificationLogRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="NotificationLogRecord"/>.</param>
    public void Configure(EntityTypeBuilder<NotificationLogRecord> builder)
    {
        builder.ToTable("NotificationLog", "hitl");
        builder.HasKey(x => x.NotificationId);
        builder.Property(x => x.NotificationId).ValueGeneratedNever();

        builder.Property(x => x.Channel).HasMaxLength(30).IsRequired();
        builder.Property(x => x.SentTo).HasMaxLength(256).IsRequired();
        builder.Property(x => x.DeliveryStatus).HasMaxLength(20).IsRequired();

        builder.HasIndex(x => x.ApprovalTaskId).HasDatabaseName("IX_NotificationLog_Task");
    }
}
