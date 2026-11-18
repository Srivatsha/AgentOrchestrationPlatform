// File: ChatSessionRecord.cs
// EF Core-mapped persistence shape for studio.ChatSessions - the per-user, per-project/workflow
// chat session the user explicitly asked for ("store all conversations/sessions, per user, per
// project, to resume and make edits later, can be shared to different team members"). Carries
// TenantId directly (like WorkflowRunRecord), so it implements IHasTenant and is the root-of-
// context table for ApplyTenantFilters' global query filter scan - its two children
// (ChatMessageRecord, ChatSessionShareRecord) carry no TenantId of their own and are reached only
// via this record's own navigation properties, the same "resolve through the tenant-filtered
// parent first" pattern WorkflowRunRecord.cs's own header documents for RunInputs/RunOutputs.

using AgentPlatform.MultiTenancy.Domain.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>studio.ChatSessions</c>.</summary>
public sealed class ChatSessionRecord : IHasTenant
{
    /// <summary>Primary key.</summary>
    public Guid SessionId { get; set; }

    /// <summary>The owning tenant - makes this record subject to <c>ApplyTenantFilters</c>' global query filter.</summary>
    public TenantId TenantId { get; set; }

    /// <summary>The project this session is scoped to, if any - <see langword="null"/> for ad hoc authoring chat with no project context yet.</summary>
    public Guid? ProjectId { get; set; }

    /// <summary>The workflow this session is scoped to, if any - <see langword="null"/> for a session not yet tied to a specific workflow.</summary>
    public Guid? WorkflowId { get; set; }

    /// <summary>The user who created this session and is the only one who may share/revoke it - see <see cref="Application.Interfaces.IChatSessionStore"/>'s own owner-only authorization doc comments.</summary>
    public Guid OwnerUserId { get; set; }

    /// <summary>A short, human-readable label for this session (Console's session list).</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>When this session was created.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>When this session last received a new message - drives <c>ListSessionsAsync</c>'s newest-first ordering.</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>This session's messages, in <see cref="ChatMessageRecord.SequenceNumber"/> order - never queried directly by <c>SessionId</c> alone from outside this record's own navigation, per this file's own header.</summary>
    public List<ChatMessageRecord> Messages { get; set; } = new();

    /// <summary>The users this session has been explicitly shared with, beyond its owner.</summary>
    public List<ChatSessionShareRecord> Shares { get; set; } = new();
}
