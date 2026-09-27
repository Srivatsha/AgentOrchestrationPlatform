// File: ISessionRecorder.cs
// The session-recording port component-technical-specification.md §6 requires: "session
// recording starts before any command is issued on the target, never after." The actual
// recording mechanism is a stub/log file in this environment (per this chunk's dispatch
// brief) - what matters, and what is genuinely testable regardless of the storage mechanism, is
// the ORDERING guarantee: StartAsync must complete before ISessionHandle.ExecuteCommandAsync can
// ever be called, and every command executed must be recorded via RecordCommandAsync. This is
// also the interface whose real implementation writes the pointer row into
// security.SessionRecordingIndex (data-model-specification.md §4.5) - the "pointer only, the
// recording bytes live in the Object Store" table this chunk's own SKILL.md names as the table
// it writes to.

namespace AgentPlatform.AgentRuntime.Application.Interfaces;

using AgentPlatform.AgentRuntime.Domain.ValueObjects;

/// <summary>
/// Starts, appends to, and stops the recording of one session - both the recording content
/// itself (a local file standing in for the Object Store here) and the real
/// <c>security.SessionRecordingIndex</c> pointer row describing it.
/// </summary>
public interface ISessionRecorder
{
    /// <summary>
    /// Starts recording a session. Must be called, and must complete, before any command is
    /// ever issued on the session's handle.
    /// </summary>
    /// <param name="sessionId">The session being recorded.</param>
    /// <param name="runId">The run this session serves.</param>
    /// <param name="nodeId">The workflow node this session serves.</param>
    /// <param name="targetType">The kind of target system.</param>
    /// <param name="startedAt">When recording started (injected clock, for deterministic ordering assertions in tests).</param>
    /// <param name="ct">Cancellation token for the start operation.</param>
    /// <returns>An opaque storage path/identifier for where the recording content lives - persisted as <c>security.SessionRecordingIndex.StoragePath</c>.</returns>
    Task<string> StartAsync(SessionId sessionId, RunId runId, string nodeId, string targetType, DateTimeOffset startedAt, CancellationToken ct);

    /// <summary>
    /// Appends one executed command and its output to an already-started recording.
    /// </summary>
    /// <param name="sessionId">The session being recorded - must already have been started via <see cref="StartAsync"/>.</param>
    /// <param name="command">The command that was issued.</param>
    /// <param name="output">The target's raw response.</param>
    /// <param name="recordedAt">When this command was recorded (injected clock).</param>
    /// <param name="ct">Cancellation token for the append operation.</param>
    Task RecordCommandAsync(SessionId sessionId, string command, string output, DateTimeOffset recordedAt, CancellationToken ct);

    /// <summary>
    /// Stops recording a session, marking its <c>security.SessionRecordingIndex.EndedAt</c> row.
    /// Idempotent - stopping a session that was never started, or already stopped, is a no-op.
    /// </summary>
    /// <param name="sessionId">The session whose recording is ending.</param>
    /// <param name="endedAt">When recording ended.</param>
    /// <param name="ct">Cancellation token for the stop operation.</param>
    Task StopAsync(SessionId sessionId, DateTimeOffset endedAt, CancellationToken ct);
}
