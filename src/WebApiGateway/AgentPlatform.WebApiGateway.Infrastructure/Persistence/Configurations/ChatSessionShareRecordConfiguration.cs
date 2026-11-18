// File: ChatSessionShareRecordConfiguration.cs
// Maps ChatSessionShareRecord onto the real studio.ChatSessionShares table. The 1:N relationship
// to its owning session is configured from the principal side in
// ChatSessionRecordConfiguration.cs; this file only configures ChatSessionShareRecord's own
// composite-primary-key table/column shape.

using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Configurations;

/// <summary>EF Core mapping for <see cref="ChatSessionShareRecord"/>.</summary>
public sealed class ChatSessionShareRecordConfiguration : IEntityTypeConfiguration<ChatSessionShareRecord>
{
    /// <summary>Maps to <c>studio.ChatSessionShares</c>, with the composite (SessionId, SharedWithUserId) primary key matching the migration script exactly.</summary>
    /// <param name="builder">The entity type builder EF Core provides for <see cref="ChatSessionShareRecord"/>.</param>
    public void Configure(EntityTypeBuilder<ChatSessionShareRecord> builder)
    {
        builder.ToTable("ChatSessionShares", "studio");
        builder.HasKey(x => new { x.SessionId, x.SharedWithUserId });

        builder.Property(x => x.SharedAt).IsRequired();
    }
}
