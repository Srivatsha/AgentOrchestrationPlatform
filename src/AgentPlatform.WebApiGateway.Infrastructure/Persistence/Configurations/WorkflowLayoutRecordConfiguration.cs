// File: WorkflowLayoutRecordConfiguration.cs
// Maps WorkflowLayoutRecord onto studio.WorkflowLayouts exactly as
// 0021_Studio_WorkflowLayoutsSchemaAndTable.sql declares it; hand-written SQL migrations own the
// DDL, this only keeps EF's model honest.

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Configurations;

/// <summary>EF Core mapping for <see cref="WorkflowLayoutRecord"/>.</summary>
public sealed class WorkflowLayoutRecordConfiguration : IEntityTypeConfiguration<WorkflowLayoutRecord>
{
    /// <summary>Maps the table, key, and the TenantId value-object conversion.</summary>
    /// <param name="builder">The entity type builder.</param>
    public void Configure(EntityTypeBuilder<WorkflowLayoutRecord> builder)
    {
        builder.ToTable("WorkflowLayouts", "studio");
        builder.HasKey(x => x.WorkflowId);
        builder.Property(x => x.WorkflowId).ValueGeneratedNever();

        builder.Property(x => x.TenantId)
            .HasConversion(id => id.Value, value => new TenantId(value))
            .IsRequired();

        builder.Property(x => x.LayoutJson).IsRequired();
        builder.Property(x => x.Direction).HasMaxLength(20).IsRequired();
        builder.Property(x => x.UpdatedAt).IsRequired();
        builder.Property(x => x.UpdatedBy).IsRequired();

        builder.HasIndex(x => x.TenantId);
    }
}
