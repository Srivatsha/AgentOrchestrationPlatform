// File: ChatMessageRecord.cs
// EF Core-mapped persistence shape for studio.ChatMessages - a 1:N child of studio.ChatSessions.
// Carries no TenantId of its own - reached only via ChatSessionRecord.Messages, never a direct
// query, per ChatSessionRecord.cs's file header. SequenceNumber (not CreatedAt) is the real
// ordering key: it is assigned by EfChatSessionStore as max+1 per session, so ordering survives
// even if two appends land within the same DATETIME2 tick or arrive slightly out of order - never
// an ORDER BY CreatedAt that would be ambiguous under exactly that race.

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>studio.ChatMessages</c>.</summary>
public sealed class ChatMessageRecord
{
    /// <summary>Primary key.</summary>
    public Guid MessageId { get; set; }

    /// <summary>The owning session's id - the foreign key to <see cref="ChatSessionRecord.SessionId"/>.</summary>
    public Guid SessionId { get; set; }

    /// <summary>This message's position within its session - the real ordering key. Assigned by the store as max+1 per session, never derived from wall-clock time.</summary>
    public int SequenceNumber { get; set; }

    /// <summary>Either "user" or "assistant" - the same two roles WorkflowStudioChatMessageHttpRequest's own doc comment documents; this is a controller-enforced literal, not a <c>ref.*</c> categorical FK, since it originates entirely from this one chat endpoint's own wire contract (see this schema's own migration script header for the full normalization rationale).</summary>
    public string Role { get; set; } = string.Empty;

    /// <summary>The message text.</summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>When this message was appended.</summary>
    public DateTime CreatedAt { get; set; }
}
