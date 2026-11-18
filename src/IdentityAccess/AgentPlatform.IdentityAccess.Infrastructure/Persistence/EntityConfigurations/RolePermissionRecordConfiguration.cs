// File: RolePermissionRecordConfiguration.cs
// EF Core Fluent configuration mapping RolePermissionRecord onto the real tenancy.RolePermissions
// table this component owns (0015_IdentityAccess_PermissionsAndRolePermissions.sql) - composite
// primary key mirrored exactly from that script's DDL.

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.IdentityAccess.Infrastructure.Persistence.Records;

/// <summary>Maps <see cref="RolePermissionRecord"/> to <c>tenancy.RolePermissions</c>.</summary>
public sealed class RolePermissionRecordConfiguration : IEntityTypeConfiguration<RolePermissionRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="RolePermissionRecord"/>.</param>
    public void Configure(EntityTypeBuilder<RolePermissionRecord> builder)
    {
        builder.ToTable("RolePermissions", "tenancy");
        builder.HasKey(x => new { x.RoleId, x.PermissionId });
    }
}
