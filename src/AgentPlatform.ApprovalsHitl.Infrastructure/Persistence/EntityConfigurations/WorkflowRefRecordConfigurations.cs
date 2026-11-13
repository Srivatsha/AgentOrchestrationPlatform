// File: WorkflowRefRecordConfigurations.cs
// EF mappings for the read-only workflow reference records onto the existing registry tables (columns
// must match the DbUp-created DDL; this component never writes these tables).

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

/// <summary>Maps <see cref="WorkflowVersionRefRecord"/> to <c>registry.WorkflowVersions</c>.</summary>
public sealed class WorkflowVersionRefRecordConfiguration : IEntityTypeConfiguration<WorkflowVersionRefRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder.</param>
    public void Configure(EntityTypeBuilder<WorkflowVersionRefRecord> builder)
    {
        builder.ToTable("WorkflowVersions", "registry");
        builder.HasKey(x => x.WorkflowVersionId);
        builder.Property(x => x.WorkflowVersionId).ValueGeneratedNever();
        builder.Property(x => x.WorkflowId).IsRequired();
    }
}

/// <summary>Maps <see cref="WorkflowDefinitionRefRecord"/> to <c>registry.WorkflowDefinitions</c>.</summary>
public sealed class WorkflowDefinitionRefRecordConfiguration : IEntityTypeConfiguration<WorkflowDefinitionRefRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder.</param>
    public void Configure(EntityTypeBuilder<WorkflowDefinitionRefRecord> builder)
    {
        builder.ToTable("WorkflowDefinitions", "registry");
        builder.HasKey(x => x.WorkflowId);
        builder.Property(x => x.WorkflowId).ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasConversion(t => t.Value, v => new TenantId(v)).IsRequired();
        builder.Property(x => x.ProjectId);
    }
}
