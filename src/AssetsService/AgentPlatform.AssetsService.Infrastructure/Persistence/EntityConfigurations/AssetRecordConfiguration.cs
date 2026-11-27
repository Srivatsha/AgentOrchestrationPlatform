// File: AssetRecordConfiguration.cs
// EF Core Fluent configuration mapping AssetRecord onto the real, already-migrated assets.Assets
// table (0015_Assets_SchemaAndTables.sql) - column lengths/nullability mirrored exactly from
// data-model-specification.md §4.1's 2026-10-02-corrected DDL, not generated fresh via EF
// migrations.

namespace AgentPlatform.AssetsService.Infrastructure.Persistence.EntityConfigurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using AgentPlatform.AssetsService.Infrastructure.Persistence.Records;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

/// <summary>Maps <see cref="AssetRecord"/> to <c>assets.Assets</c>.</summary>
public sealed class AssetRecordConfiguration : IEntityTypeConfiguration<AssetRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="AssetRecord"/>.</param>
    public void Configure(EntityTypeBuilder<AssetRecord> builder)
    {
        builder.ToTable("Assets", "assets");
        builder.HasKey(x => x.AssetId);
        builder.Property(x => x.AssetId).ValueGeneratedNever();

        builder.Property(x => x.TenantId)
            .HasConversion(t => t.Value, v => new TenantId(v))
            .IsRequired();

        builder.Property(x => x.ProjectId);

        builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
        builder.Property(x => x.AssetTypeId).IsRequired();

        builder.Property(x => x.TextValue);
        builder.Property(x => x.IntegerValue);
        builder.Property(x => x.BoolValue);
        builder.Property(x => x.JsonValue);
        builder.Property(x => x.CredentialTargetType).HasMaxLength(100);
        builder.Property(x => x.CredentialScopeName).HasMaxLength(200);
        builder.Property(x => x.CredentialKind).HasMaxLength(30);

        builder.Property(x => x.IsSecret).IsRequired();

        builder.Property(x => x.CreatedAt).IsRequired();
        builder.Property(x => x.UpdatedAt).IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.ProjectId, x.Name })
            .IsUnique()
            .HasDatabaseName("UQ_Assets_Tenant_Project_Name");
    }
}
