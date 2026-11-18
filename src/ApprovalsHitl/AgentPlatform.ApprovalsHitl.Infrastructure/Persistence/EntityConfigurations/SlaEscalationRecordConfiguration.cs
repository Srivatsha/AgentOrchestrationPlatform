// File: SlaEscalationRecordConfiguration.cs
// EF Core Fluent configuration mapping SlaEscalationRecord onto the real, already-migrated
// hitl.SlaEscalations table - column lengths mirrored exactly from
// data-model-specification.md §4.4.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>Maps <see cref="SlaEscalationRecord"/> to <c>hitl.SlaEscalations</c>.</summary>
public sealed class SlaEscalationRecordConfiguration : IEntityTypeConfiguration<SlaEscalationRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="SlaEscalationRecord"/>.</param>
    public void Configure(EntityTypeBuilder<SlaEscalationRecord> builder)
    {
        builder.ToTable("SlaEscalations", "hitl");
        builder.HasKey(x => x.EscalationId);
        builder.Property(x => x.EscalationId).ValueGeneratedNever();

        builder.Property(x => x.Reason).HasMaxLength(200).IsRequired();
    }
}
