// File: TenantPromotionPolicyRecordConfiguration.cs
// Maps onto registry.TenantPromotionPolicy (0012_Registry_WorkflowRegistryExtensions.sql, this
// component's own addition).

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.EntityConfigurations;

/// <summary>Maps <see cref="TenantPromotionPolicyRecord"/> to <c>registry.TenantPromotionPolicy</c>.</summary>
public sealed class TenantPromotionPolicyRecordConfiguration : IEntityTypeConfiguration<TenantPromotionPolicyRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="TenantPromotionPolicyRecord"/>.</param>
    public void Configure(EntityTypeBuilder<TenantPromotionPolicyRecord> builder)
    {
        builder.ToTable("TenantPromotionPolicy", "registry");

        builder.Property(x => x.TenantId)
            .HasConversion(t => t.Value, v => new TenantId(v));
        builder.HasKey(x => x.TenantId);

        builder.Property(x => x.UpdatedAt).IsRequired();
    }
}
