// File: ProjectRecordConfiguration.cs
// EF Core Fluent configuration mapping ProjectRecord onto the real, already-migrated
// projects.Projects table (0014_Projects_SchemaAndTables.sql) - column lengths/nullability
// mirrored exactly from data-model-specification.md §4.1, not generated fresh via EF migrations.

namespace AgentPlatform.ProjectsService.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.ProjectsService.Infrastructure.Persistence.Records;

/// <summary>Maps <see cref="ProjectRecord"/> to <c>projects.Projects</c>.</summary>
public sealed class ProjectRecordConfiguration : IEntityTypeConfiguration<ProjectRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="ProjectRecord"/>.</param>
    public void Configure(EntityTypeBuilder<ProjectRecord> builder)
    {
        builder.ToTable("Projects", "projects");
        builder.HasKey(x => x.ProjectId);
        builder.Property(x => x.ProjectId).ValueGeneratedNever();

        builder.Property(x => x.TenantId)
            .HasConversion(t => t.Value, v => new TenantId(v))
            .IsRequired();

        builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(1000);
        builder.Property(x => x.StatusId).IsRequired();
        builder.Property(x => x.CreatedAt).IsRequired();

        builder.HasIndex(x => x.TenantId).HasDatabaseName("IX_Projects_Tenant");
        builder.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasDatabaseName("UQ_Projects_Tenant_Name");
    }
}
