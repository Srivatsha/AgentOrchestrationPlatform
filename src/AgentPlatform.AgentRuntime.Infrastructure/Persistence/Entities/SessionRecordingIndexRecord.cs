// File: SessionRecordingIndexRecord.cs
// The EF Core-mapped shape of the real security.SessionRecordingIndex table
// (data-model-specification.md §4.5) - "pointer only, the recording bytes live in the Object
// Store." This chunk's own SKILL.md names this table as the one it writes to. Kept in its own
// file, mirroring build-credential-broker's Infrastructure/Persistence/Entities/ convention, so
// the EF mapping shape is visible independent of the DbContext that registers it.

namespace AgentPlatform.AgentRuntime.Infrastructure.Persistence.Entities;

/// <summary>EF Core entity mapped 1:1 to <c>security.SessionRecordingIndex</c>.</summary>
public sealed class SessionRecordingIndexRecord
{
    /// <summary>Primary key - this recording's own identifier.</summary>
    public Guid SessionRecordingId { get; set; }

    /// <summary>The run this recording belongs to - a real, enforced foreign key to <c>execution.RunHistory</c>.</summary>
    public Guid RunId { get; set; }

    /// <summary>The workflow node this recording belongs to.</summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>The kind of target system this session connected to.</summary>
    public string TargetType { get; set; } = string.Empty;

    /// <summary>Where the recording's actual bytes/log lines live (a local file path in this environment; an Object Store key in a real deployment).</summary>
    public string StoragePath { get; set; } = string.Empty;

    /// <summary>When recording started - must be strictly before the timestamp of any recorded command.</summary>
    public DateTime StartedAt { get; set; }

    /// <summary>When recording ended, or <see langword="null"/> while the session is still open.</summary>
    public DateTime? EndedAt { get; set; }
}
