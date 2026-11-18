// File: ChatSessionShareRecord.cs
// EF Core-mapped persistence shape for studio.ChatSessionShares - the M:N associative row backing
// "can be shared to different team members." Carries no TenantId of its own - reached only via
// ChatSessionRecord.Shares (or a direct SessionId-scoped query that is itself only ever reached
// after the owning session has already passed the tenant filter), never queried independently by
// SharedWithUserId alone across tenants, per ChatSessionRecord.cs's file header.

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>studio.ChatSessionShares</c>.</summary>
public sealed class ChatSessionShareRecord
{
    /// <summary>Part of the composite primary key: the shared session's id.</summary>
    public Guid SessionId { get; set; }

    /// <summary>Part of the composite primary key: the user this session was shared with.</summary>
    public Guid SharedWithUserId { get; set; }

    /// <summary>When this share was granted.</summary>
    public DateTime SharedAt { get; set; }
}
