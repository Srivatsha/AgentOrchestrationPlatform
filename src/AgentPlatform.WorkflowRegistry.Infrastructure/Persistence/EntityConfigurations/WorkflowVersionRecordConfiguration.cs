// File: WorkflowVersionRecordConfiguration.cs
// Maps onto the real, already-migrated registry.WorkflowVersions table
// (build-data-model-migrations, 0003_Registry.sql). GraphDocument's immutability once Status
// leaves 'Draft' is enforced application-side by WorkflowRegistryDbContext.SaveChangesAsync's
// pre-commit guard and database-side by the INSTEAD OF UPDATE trigger from
// 0010_Integrity_ImmutabilityTrigger.sql - neither is expressed as an EF Core mapping concern
// here, both operate above/below this layer respectively.
//
// UseSqlOutputClause(false) is required, not optional, on this specific table: EF Core 8 defaults
// every UPDATE to an OUTPUT clause (to read back database-generated values in the same round
// trip), and SQL Server categorically refuses OUTPUT without INTO on any table that has a
// trigger - which registry.WorkflowVersions does, by design, per this table's own immutability
// trigger. Discovered for real running PromotionServiceIntegrationTests's UPDATE-only Status
// transitions against the live database, not assumed from documentation.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.EntityConfigurations;

/// <summary>Maps <see cref="WorkflowVersionRecord"/> to <c>registry.WorkflowVersions</c>.</summary>
public sealed class WorkflowVersionRecordConfiguration : IEntityTypeConfiguration<WorkflowVersionRecord>
{
    /// <summary>Configures the entity-to-table mapping.</summary>
    /// <param name="builder">The builder for <see cref="WorkflowVersionRecord"/>.</param>
    public void Configure(EntityTypeBuilder<WorkflowVersionRecord> builder)
    {
        builder.ToTable("WorkflowVersions", "registry", tableBuilder => tableBuilder.UseSqlOutputClause(false));
        builder.HasKey(x => x.WorkflowVersionId);

        builder.Property(x => x.GraphDocument).IsRequired();
        builder.Property(x => x.ContentHash).HasMaxLength(32).IsFixedLength().IsRequired();
        builder.Property(x => x.Status).HasMaxLength(20).IsRequired();
        builder.Property(x => x.CreatedAt).IsRequired();

        builder.HasIndex(x => new { x.WorkflowId, x.VersionNumber }).IsUnique().HasDatabaseName("UQ_WorkflowVersions_WorkflowNumber");
        builder.HasIndex(x => new { x.WorkflowId, x.Status }).HasDatabaseName("IX_WorkflowVersions_Workflow_Status");
    }
}
