// File: AllowedCredentialScopeRecordConfiguration.cs
// Maps onto registry.AllowedCredentialScopes (0029_Registry_AllowedCredentialScopes.sql).

using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.EntityConfigurations;

/// <summary>Maps <see cref="AllowedCredentialScopeRecord"/> to <c>registry.AllowedCredentialScopes</c>.</summary>
public sealed class AllowedCredentialScopeRecordConfiguration : IEntityTypeConfiguration<AllowedCredentialScopeRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="AllowedCredentialScopeRecord"/>.</param>
    public void Configure(EntityTypeBuilder<AllowedCredentialScopeRecord> builder)
    {
        builder.ToTable("AllowedCredentialScopes", "registry");
        builder.HasKey(x => new { x.TargetType, x.ScopeName });

        builder.Property(x => x.TargetType).HasMaxLength(50).IsRequired();
        builder.Property(x => x.ScopeName).HasMaxLength(100).IsRequired();
    }
}
