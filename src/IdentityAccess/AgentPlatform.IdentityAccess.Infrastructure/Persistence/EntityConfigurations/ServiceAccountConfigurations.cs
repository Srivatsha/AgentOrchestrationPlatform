// File: ServiceAccountConfigurations.cs
// EF Core fluent mappings for the service account tables created by migration 0040.

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.IdentityAccess.Infrastructure.Persistence.Records;

/// <summary>Maps <see cref="ServiceAccountRecord"/> to <c>tenancy.ServiceAccounts</c>.</summary>
public sealed class ServiceAccountRecordConfiguration : IEntityTypeConfiguration<ServiceAccountRecord>
{
    /// <summary>Configures the mapping.</summary>
    /// <param name="builder">The entity builder.</param>
    public void Configure(EntityTypeBuilder<ServiceAccountRecord> builder)
    {
        builder.ToTable("ServiceAccounts", "tenancy");
        builder.HasKey(x => x.ServiceAccountId);
        builder.Property(x => x.ClientId).HasMaxLength(128);
    }
}

/// <summary>Maps <see cref="ServiceAccountPermissionRecord"/> to <c>tenancy.ServiceAccountPermissions</c>.</summary>
public sealed class ServiceAccountPermissionRecordConfiguration : IEntityTypeConfiguration<ServiceAccountPermissionRecord>
{
    /// <summary>Configures the mapping.</summary>
    /// <param name="builder">The entity builder.</param>
    public void Configure(EntityTypeBuilder<ServiceAccountPermissionRecord> builder)
    {
        builder.ToTable("ServiceAccountPermissions", "tenancy");
        builder.HasKey(x => new { x.ServiceAccountId, x.PermissionCode });
        builder.Property(x => x.PermissionCode).HasMaxLength(100);
    }
}
