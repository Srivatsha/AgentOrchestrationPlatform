// File: TenantUserRoleRecordConfiguration.cs
// EF Core Fluent configuration mapping TenantUserRoleRecord onto the real, already-migrated
// tenancy.TenantUserRoles table - composite primary key mirrored exactly from that table's own real
// DDL (data-model-specification.md's tenancy schema). No global tenant query filter is attached
// here - see IdentityAccessDbContext.cs's header for why every query against this table instead
// takes TenantId as an explicit method parameter.

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.IdentityAccess.Infrastructure.Persistence.Records;

/// <summary>Maps <see cref="TenantUserRoleRecord"/> to <c>tenancy.TenantUserRoles</c>.</summary>
public sealed class TenantUserRoleRecordConfiguration : IEntityTypeConfiguration<TenantUserRoleRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="TenantUserRoleRecord"/>.</param>
    public void Configure(EntityTypeBuilder<TenantUserRoleRecord> builder)
    {
        builder.ToTable("TenantUserRoles", "tenancy");
        builder.HasKey(x => new { x.TenantId, x.UserId, x.RoleId });
    }
}
