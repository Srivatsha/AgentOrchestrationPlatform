// File: QueueItemRecordConfiguration.cs
// EF Core Fluent configuration mapping QueueItemRecord onto the real, already-migrated
// queues.QueueItems table (0016_Queues_SchemaAndTables.sql) - column lengths/nullability mirrored
// exactly from data-model-specification.md §4.1, not generated fresh via EF migrations.
//
// No HasOne/navigation to WorkQueueRecord is configured - see QueueItemRecord.cs's header for why:
// EfQueueConsumer/EfQueueMaintenanceService resolve the owning queue via a correlated scalar
// subquery directly against QueuesDbContext.WorkQueues, not a navigation property, because the
// navigation shape failed to translate inside ExecuteUpdateAsync. QueueId remains a plain property;
// the real FK constraint lives in the migration-script DDL (0016_Queues_SchemaAndTables.sql), not
// EF Core's own relationship metadata.

namespace AgentPlatform.QueuesService.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.QueuesService.Infrastructure.Persistence.Records;

/// <summary>Maps <see cref="QueueItemRecord"/> to <c>queues.QueueItems</c>.</summary>
public sealed class QueueItemRecordConfiguration : IEntityTypeConfiguration<QueueItemRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="QueueItemRecord"/>.</param>
    public void Configure(EntityTypeBuilder<QueueItemRecord> builder)
    {
        // The table carries the write-once trigger of migration 0077; declaring it makes EF use OUTPUT ... INTO for any generated value, which a table with a trigger requires.
        builder.ToTable("QueueItems", "queues", table => table.HasTrigger("TR_QueueItems_InputMetadataImmutable"));
        builder.HasKey(x => x.ItemId);
        builder.Property(x => x.ItemId).ValueGeneratedNever();

        builder.Property(x => x.StatusId).IsRequired();
        builder.Property(x => x.Priority).IsRequired();
        builder.Property(x => x.SpecificContent).IsRequired();
        builder.Property(x => x.Reference).HasMaxLength(400);
        builder.Property(x => x.RetryCount).IsRequired();
        builder.Property(x => x.CreatedAt).IsRequired();
        builder.Property(x => x.BatchId).HasMaxLength(100);
        builder.Property(x => x.AddedByNodeKey).HasMaxLength(300);

        // InputMetadata is written once, when the item is added. EF never writes it again: an UPDATE built by SaveChanges leaves it out even if the tracked value was changed.
        // (The database also refuses the change with the trigger of migration 0077, once applied. See docs/queue-dispatch.md.)
        builder.Property(x => x.InputMetadata).Metadata.SetAfterSaveBehavior(Microsoft.EntityFrameworkCore.Metadata.PropertySaveBehavior.Ignore);

        builder.HasIndex(x => new { x.QueueId, x.StatusId, x.Priority, x.CreatedAt }).HasDatabaseName("IX_QueueItems_Claimable");
        builder.HasIndex(x => new { x.QueueId, x.Reference })
            .IsUnique()
            .HasDatabaseName("UQ_QueueItems_Queue_Reference")
            .HasFilter("[Reference] IS NOT NULL");
    }
}
