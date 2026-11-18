// File: ProjectMemberRecordConfiguration.cs
// EF Core Fluent configuration mapping ProjectMemberRecord onto the real, already-migrated
// projects.ProjectMembers table (0014_Projects_SchemaAndTables.sql).

namespace AgentPlatform.ProjectsService.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.ProjectsService.Infrastructure.Persistence.Records;

/// <summary>Maps <see cref="ProjectMemberRecord"/> to <c>projects.ProjectMembers</c>.</summary>
public sealed class ProjectMemberRecordConfiguration : IEntityTypeConfiguration<ProjectMemberRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="ProjectMemberRecord"/>.</param>
    public void Configure(EntityTypeBuilder<ProjectMemberRecord> builder)
    {
        builder.ToTable("ProjectMembers", "projects");
        builder.HasKey(x => new { x.ProjectId, x.UserId });

        builder.Property(x => x.RoleId).IsRequired();
        builder.Property(x => x.AddedAt).IsRequired();
    }
}
