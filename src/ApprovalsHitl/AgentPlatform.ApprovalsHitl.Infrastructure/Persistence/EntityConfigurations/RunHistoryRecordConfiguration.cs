// File: RunHistoryRecordConfiguration.cs
// EF Core Fluent configuration mapping RunHistoryRecord onto the real, already-migrated
// execution.RunHistory table - a table this component reads but does not own, mapping only the
// two columns it actually needs (RunId, TenantId), matching build-credential-broker's identically
// narrow RunHistoryRecord mapping.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>Maps <see cref="RunHistoryRecord"/> to <c>execution.RunHistory</c>.</summary>
public sealed class RunHistoryRecordConfiguration : IEntityTypeConfiguration<RunHistoryRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="RunHistoryRecord"/>.</param>
    public void Configure(EntityTypeBuilder<RunHistoryRecord> builder)
    {
        builder.ToTable("RunHistory", "execution");
        builder.HasKey(x => x.RunId);
        builder.Property(x => x.RunId).ValueGeneratedNever();

        builder.Property(x => x.WorkflowVersionId).IsRequired();
        builder.Property(x => x.TenantId)
            .HasConversion(t => t.Value, v => new TenantId(v))
            .IsRequired();
    }
}
