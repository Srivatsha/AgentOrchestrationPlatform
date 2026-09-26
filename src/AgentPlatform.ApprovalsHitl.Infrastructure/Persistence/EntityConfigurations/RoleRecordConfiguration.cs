// File: RoleRecordConfiguration.cs
// EF Core Fluent configuration mapping RoleRecord onto the real, already-migrated tenancy.Roles
// table - a reference table this component reads but does not own.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>Maps <see cref="RoleRecord"/> to <c>tenancy.Roles</c>.</summary>
public sealed class RoleRecordConfiguration : IEntityTypeConfiguration<RoleRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="RoleRecord"/>.</param>
    public void Configure(EntityTypeBuilder<RoleRecord> builder)
    {
        builder.ToTable("Roles", "tenancy");
        builder.HasKey(x => x.RoleId);
        builder.Property(x => x.RoleId).ValueGeneratedNever();

        builder.Property(x => x.Name).HasMaxLength(50).IsRequired();
    }
}
