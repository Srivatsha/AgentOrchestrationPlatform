// File: ChatSessionRecordConfiguration.cs
// Maps ChatSessionRecord (+ its two 1:N children) onto the real, migrated studio.ChatSessions/
// ChatMessages/ChatSessionShares tables (0020_Studio_ChatSchemaAndTables.sql) - column names,
// types, and the FK/index shapes match that script exactly; no new column is introduced here.

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Configurations;

/// <summary>EF Core mapping for <see cref="ChatSessionRecord"/> and its 1:N children.</summary>
public sealed class ChatSessionRecordConfiguration : IEntityTypeConfiguration<ChatSessionRecord>
{
    /// <summary>
    /// Configures the table mapping, the TenantId value-object conversion, and the two 1:N
    /// relationships to ChatMessages/ChatSessionShares.
    /// </summary>
    /// <param name="builder">The entity type builder EF Core provides for <see cref="ChatSessionRecord"/>.</param>
    /// <remarks>
    /// Steps:
    /// 1. Map to studio.ChatSessions with SessionId as the primary key.
    /// 2. Convert TenantId to/from its underlying Guid, exactly as WorkflowRunRecordConfiguration
    ///    already does for execution.RunHistory.
    /// 3. Index (TenantId, OwnerUserId) and WorkflowId, matching the migration script's own
    ///    IX_ChatSessions_Tenant_Owner / IX_ChatSessions_Workflow index declarations - EF Core's
    ///    migrations are hand-written SQL in this project (see that script's own header), so these
    ///    HasIndex calls exist only to keep this model's metadata honest about what the real schema
    ///    already contains, never to generate DDL themselves.
    /// 4. Configure the two 1:N relationships to ChatMessageRecord/ChatSessionShareRecord, both
    ///    keyed by SessionId.
    /// </remarks>
    public void Configure(EntityTypeBuilder<ChatSessionRecord> builder)
    {
        builder.ToTable("ChatSessions", "studio");
        builder.HasKey(x => x.SessionId);

        builder.Property(x => x.TenantId)
            .HasConversion(id => id.Value, value => new TenantId(value))
            .IsRequired();

        builder.Property(x => x.ProjectId);
        builder.Property(x => x.WorkflowId);
        builder.Property(x => x.OwnerUserId).IsRequired();
        builder.Property(x => x.Title).HasMaxLength(200).IsRequired();
        builder.Property(x => x.CreatedAt).IsRequired();
        builder.Property(x => x.UpdatedAt).IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.OwnerUserId });
        builder.HasIndex(x => x.WorkflowId);

        builder.HasMany(x => x.Messages)
            .WithOne()
            .HasForeignKey(x => x.SessionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Shares)
            .WithOne()
            .HasForeignKey(x => x.SessionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
