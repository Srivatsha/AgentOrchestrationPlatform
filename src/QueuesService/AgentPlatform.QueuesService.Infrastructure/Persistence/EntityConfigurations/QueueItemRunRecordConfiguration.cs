// File: QueueItemRunRecordConfiguration.cs
// Maps the queue consumer's link table and the key-only RunHistory view onto the already-migrated tables (migration 0060 and 0004).

namespace AgentPlatform.QueuesService.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.QueuesService.Infrastructure.Persistence.Records;

/// <summary>Maps <see cref="QueueItemRunRecord"/> to <c>queues.QueueItemRuns</c>.</summary>
public sealed class QueueItemRunRecordConfiguration : IEntityTypeConfiguration<QueueItemRunRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="QueueItemRunRecord"/>.</param>
    public void Configure(EntityTypeBuilder<QueueItemRunRecord> builder)
    {
        builder.ToTable("QueueItemRuns", "queues");
        builder.HasKey(x => new { x.ItemId, x.Attempt });
        builder.Property(x => x.RunId).IsRequired();
        builder.Property(x => x.TriggerId).IsRequired();
        builder.Property(x => x.ClaimedAt).IsRequired();
        builder.Property(x => x.StartedAt).IsRequired();
    }
}
