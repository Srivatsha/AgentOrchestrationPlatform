// File: WorkflowCommentRecordConfiguration.cs
// Maps WorkflowCommentRecord onto studio.WorkflowComments exactly as 0026 declares it.

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Configurations;

/// <summary>EF Core mapping for <see cref="WorkflowCommentRecord"/>.</summary>
public sealed class WorkflowCommentRecordConfiguration : IEntityTypeConfiguration<WorkflowCommentRecord>
{
    /// <summary>Maps table, key and the TenantId conversion.</summary>
    /// <param name="builder">The entity type builder.</param>
    public void Configure(EntityTypeBuilder<WorkflowCommentRecord> builder)
    {
        builder.ToTable("WorkflowComments", "studio");
        builder.HasKey(x => x.CommentId);
        builder.Property(x => x.CommentId).ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasConversion(id => id.Value, value => new TenantId(value)).IsRequired();
        builder.Property(x => x.NodeId).HasMaxLength(200);
        builder.Property(x => x.Body).HasMaxLength(4000).IsRequired();
        builder.HasIndex(x => new { x.WorkflowId, x.CreatedAt });
        builder.HasIndex(x => x.ParentCommentId);
        builder.HasIndex(x => x.TenantId);
    }
}
