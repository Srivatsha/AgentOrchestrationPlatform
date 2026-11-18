// File: PermissionRecordConfiguration.cs
// EF Core Fluent configuration mapping PermissionRecord onto the real tenancy.Permissions table
// this component owns (0015_IdentityAccess_PermissionsAndRolePermissions.sql) - column
// lengths/nullability mirrored exactly from that script's DDL.

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.IdentityAccess.Infrastructure.Persistence.Records;

/// <summary>Maps <see cref="PermissionRecord"/> to <c>tenancy.Permissions</c>.</summary>
public sealed class PermissionRecordConfiguration : IEntityTypeConfiguration<PermissionRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="PermissionRecord"/>.</param>
    public void Configure(EntityTypeBuilder<PermissionRecord> builder)
    {
        builder.ToTable("Permissions", "tenancy");
        builder.HasKey(x => x.PermissionId);
        builder.Property(x => x.PermissionId).ValueGeneratedNever();

        builder.Property(x => x.Code).HasMaxLength(100).IsRequired();
        builder.HasIndex(x => x.Code).IsUnique().HasDatabaseName("UQ_Permissions_Code");
    }
}
