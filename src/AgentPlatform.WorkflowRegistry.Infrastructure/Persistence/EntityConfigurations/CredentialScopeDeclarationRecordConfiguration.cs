// File: CredentialScopeDeclarationRecordConfiguration.cs
// Maps onto the real, already-migrated registry.CredentialScopeDeclarations table
// (build-data-model-migrations, 0003_Registry.sql).

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.EntityConfigurations;

/// <summary>Maps <see cref="CredentialScopeDeclarationRecord"/> to <c>registry.CredentialScopeDeclarations</c>.</summary>
public sealed class CredentialScopeDeclarationRecordConfiguration : IEntityTypeConfiguration<CredentialScopeDeclarationRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="CredentialScopeDeclarationRecord"/>.</param>
    public void Configure(EntityTypeBuilder<CredentialScopeDeclarationRecord> builder)
    {
        builder.ToTable("CredentialScopeDeclarations", "registry");
        builder.HasKey(x => new { x.WorkflowVersionId, x.TargetType, x.ScopeName });

        builder.Property(x => x.TargetType).HasMaxLength(50).IsRequired();
        builder.Property(x => x.ScopeName).HasMaxLength(100).IsRequired();
    }
}
