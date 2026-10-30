// File: WorkQueueRecordConfiguration.cs
// EF Core Fluent configuration mapping WorkQueueRecord onto the real, already-migrated
// queues.WorkQueues table (0016_Queues_SchemaAndTables.sql) - column lengths/nullability mirrored
// exactly from data-model-specification.md §4.1, not generated fresh via EF migrations.

namespace AgentPlatform.QueuesService.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.QueuesService.Infrastructure.Persistence.Records;

/// <summary>Maps <see cref="WorkQueueRecord"/> to <c>queues.WorkQueues</c>.</summary>
public sealed class WorkQueueRecordConfiguration : IEntityTypeConfiguration<WorkQueueRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="WorkQueueRecord"/>.</param>
    public void Configure(EntityTypeBuilder<WorkQueueRecord> builder)
    {
        builder.ToTable("WorkQueues", "queues");
        builder.HasKey(x => x.QueueId);
        builder.Property(x => x.QueueId).ValueGeneratedNever();

        builder.Property(x => x.TenantId)
            .HasConversion(t => t.Value, v => new TenantId(v))
            .IsRequired();

        builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
        builder.Property(x => x.MaxRetries).IsRequired();
        builder.Property(x => x.CreatedAt).IsRequired();

        builder.HasIndex(x => x.TenantId).HasDatabaseName("IX_WorkQueues_Tenant");
        builder.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasDatabaseName("UQ_WorkQueues_Tenant_Name");
    }
}
