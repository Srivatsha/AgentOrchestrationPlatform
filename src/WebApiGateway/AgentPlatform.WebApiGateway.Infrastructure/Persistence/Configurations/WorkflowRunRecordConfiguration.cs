// File: WorkflowRunRecordConfiguration.cs
// Maps WorkflowRunRecord (+ its two 1:1 children) onto the real, already-migrated
// execution.RunHistory/RunInputs/RunOutputs tables (build-data-model-migrations, commit
// 2e1e46e) - column names, types, and the shared-primary-key 1:1 relationships match
// data-model-specification.md §4.3 exactly; no new column is introduced here.

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Configurations;

/// <summary>EF Core mapping for <see cref="WorkflowRunRecord"/> and its 1:1 children.</summary>
public sealed class WorkflowRunRecordConfiguration : IEntityTypeConfiguration<WorkflowRunRecord>
{
    /// <summary>
    /// Configures the table mapping, the TenantId value-object conversion, and the two 1:1
    /// owned-shared-key relationships to RunInputs/RunOutputs.
    /// </summary>
    /// <param name="builder">The entity type builder EF Core provides for <see cref="WorkflowRunRecord"/>.</param>
    /// <remarks>
    /// Steps:
    /// 1. Map to execution.RunHistory with RunId as the primary key.
    /// 2. Convert TenantId to/from its underlying Guid (the Multi-Tenancy library's own value
    ///    object has no built-in EF Core converter, since it must stay free of an EF Core
    ///    package reference itself).
    /// 3. Configure the one-to-one relationships to RunInputRecord/RunOutputRecord, both keyed by
    ///    the same RunId (a shared primary key, matching the real schema's own
    ///    "RunId UNIQUEIDENTIFIER PRIMARY KEY REFERENCES execution.RunHistory(RunId)" shape).
    /// </remarks>
    public void Configure(EntityTypeBuilder<WorkflowRunRecord> builder)
    {
        builder.ToTable("RunHistory", "execution");
        builder.HasKey(x => x.RunId);

        builder.Property(x => x.TenantId)
            .HasConversion(id => id.Value, value => new TenantId(value))
            .IsRequired();

        builder.Property(x => x.WorkflowVersionId).IsRequired();
        builder.Property(x => x.TriggerId);
        builder.Property(x => x.IntakeMessageId); // build-email-intake Q1
        builder.Property(x => x.RerunOfRunId);
        builder.Property(x => x.StartedByUserId);
        builder.Property(x => x.Status).HasMaxLength(20).IsRequired();
        builder.Property(x => x.DtfInstanceId).HasMaxLength(100).IsRequired();
        builder.HasIndex(x => x.DtfInstanceId).IsUnique();
        builder.Property(x => x.StartedAt);
        builder.Property(x => x.CompletedAt);
        builder.HasIndex(x => new { x.TenantId, x.Status });
        builder.HasIndex(x => x.WorkflowVersionId);

        builder.HasOne(x => x.Input)
            .WithOne()
            .HasForeignKey<RunInputRecord>(x => x.RunId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Output)
            .WithOne()
            .HasForeignKey<RunOutputRecord>(x => x.RunId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
