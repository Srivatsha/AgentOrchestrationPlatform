// File: UserRecordConfiguration.cs
// EF Core Fluent configuration mapping UserRecord onto the real, already-migrated tenancy.Users
// table - a global identity table this component reads but does not own.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>Maps <see cref="UserRecord"/> to <c>tenancy.Users</c>.</summary>
public sealed class UserRecordConfiguration : IEntityTypeConfiguration<UserRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="UserRecord"/>.</param>
    public void Configure(EntityTypeBuilder<UserRecord> builder)
    {
        builder.ToTable("Users", "tenancy");
        builder.HasKey(x => x.UserId);
        builder.Property(x => x.UserId).ValueGeneratedNever();

        builder.Property(x => x.Email).HasMaxLength(256).IsRequired();
        builder.Property(x => x.DisplayName).HasMaxLength(200).IsRequired();
    }
}
