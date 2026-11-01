// File: ChatMessageRecordConfiguration.cs
// Maps ChatMessageRecord onto the real studio.ChatMessages table. The 1:N relationship itself is
// configured from the principal side in ChatSessionRecordConfiguration.cs; this file only
// configures ChatMessageRecord's own table/column shape, including the UQ_ChatMessages_Session_
// Sequence unique constraint the migration script declares (SessionId, SequenceNumber) - the
// database-level backstop that makes a sequence-number collision a real constraint violation,
// not just an application-level convention.

using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Configurations;

/// <summary>EF Core mapping for <see cref="ChatMessageRecord"/>.</summary>
public sealed class ChatMessageRecordConfiguration : IEntityTypeConfiguration<ChatMessageRecord>
{
    /// <summary>Maps to <c>studio.ChatMessages</c>, keyed by <c>MessageId</c>, with the (SessionId, SequenceNumber) unique constraint the real schema enforces.</summary>
    /// <param name="builder">The entity type builder EF Core provides for <see cref="ChatMessageRecord"/>.</param>
    public void Configure(EntityTypeBuilder<ChatMessageRecord> builder)
    {
        builder.ToTable("ChatMessages", "studio");
        builder.HasKey(x => x.MessageId);

        builder.Property(x => x.SessionId).IsRequired();
        builder.Property(x => x.SequenceNumber).IsRequired();
        builder.Property(x => x.Role).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Content).IsRequired();
        builder.Property(x => x.CreatedAt).IsRequired();

        builder.HasIndex(x => new { x.SessionId, x.SequenceNumber }).IsUnique();
    }
}
