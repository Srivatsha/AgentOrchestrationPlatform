// File: WorkflowDefinitionRecordConfiguration.cs
// EF Core Fluent configuration mapping WorkflowDefinitionRecord onto the real,
// already-migrated registry.WorkflowDefinitions table (build-data-model-migrations,
// 0003_Registry.sql) - this component maps onto existing DbUp-created DDL rather than
// generating its own via EF migrations, so every column/constraint here must match that
// script exactly, not the other way around.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.EntityConfigurations;

/// <summary>Maps <see cref="WorkflowDefinitionRecord"/> to <c>registry.WorkflowDefinitions</c>.</summary>
public sealed class WorkflowDefinitionRecordConfiguration : IEntityTypeConfiguration<WorkflowDefinitionRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="WorkflowDefinitionRecord"/>.</param>
    public void Configure(EntityTypeBuilder<WorkflowDefinitionRecord> builder)
    {
        builder.ToTable("WorkflowDefinitions", "registry");
        builder.HasKey(x => x.WorkflowId);

        builder.Property(x => x.TenantId)
            .HasConversion(t => t.Value, v => new TenantId(v))
            .IsRequired();

        builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(1000);
        // Added 2026-10-30 (flat project scoping): maps the nullable ProjectId column
        // 0014_Projects_SchemaAndTables.sql already added via ALTER TABLE - no schema change
        // needed here, only this EF mapping, which never previously existed.
        builder.Property(x => x.ProjectId);
        builder.Property(x => x.CreatedAt).IsRequired();

        builder.HasIndex(x => x.TenantId).HasDatabaseName("IX_WorkflowDefinitions_Tenant");
        // Names are unique per project (0046), not per tenant: one filtered unique index for workflows in
        // a project and one for workflows with no project. Names and filters match the migration.
        builder.HasIndex(x => new { x.TenantId, x.ProjectId, x.Name }).IsUnique()
            .HasDatabaseName("UQ_WorkflowDefinitions_ProjectName")
            .HasFilter("[DeletedAt] IS NULL AND [ProjectId] IS NOT NULL");
        builder.HasIndex(x => new { x.TenantId, x.Name }).IsUnique()
            .HasDatabaseName("UQ_WorkflowDefinitions_NoProjectName")
            .HasFilter("[DeletedAt] IS NULL AND [ProjectId] IS NULL");
        builder.HasIndex(x => x.ProjectId).HasDatabaseName("IX_WorkflowDefinitions_Project");
    }
}
