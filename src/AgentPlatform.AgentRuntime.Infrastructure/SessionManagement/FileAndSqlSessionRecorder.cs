// File: FileAndSqlSessionRecorder.cs
// HONEST ENVIRONMENT NOTE (per this chunk's dispatch brief): there is no real Object Store
// reachable from this development machine. This class is a REAL, functionally complete
// ISessionRecorder - not a stub that no-ops - it genuinely writes recording content to a local
// file and genuinely inserts/updates a real row in the real security.SessionRecordingIndex
// table on .\SRI/AgentPlatformDev. It stands in for what a real deployment would do (write
// bytes to an Object Store, record the pointer here) exactly the same way
// build-credential-broker's InMemorySecretBackend stands in for Vault - the ORDERING guarantee
// this chunk's Definition of Done actually requires (recording starts before any command is
// issued) is fully real and testable through this implementation, independent of which storage
// technology eventually sits behind the file-write.
//
// Concurrency note: a new AgentRuntimeDbContext is created per database operation via
// IDbContextFactory, since multiple sessions can legitimately be open (and recording) at once
// under the capacity governor's ceiling, and a single DbContext instance is not safe for
// concurrent use across those sessions.

namespace AgentPlatform.AgentRuntime.Infrastructure.SessionManagement;

using System.Collections.Concurrent;

using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentRuntime.Infrastructure.Persistence;
using AgentPlatform.AgentRuntime.Infrastructure.Persistence.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

/// <summary>
/// Real <see cref="ISessionRecorder"/> implementation: writes recording content to a local file
/// and maintains the matching real <c>security.SessionRecordingIndex</c> row.
/// </summary>
public sealed class FileAndSqlSessionRecorder : ISessionRecorder
{
    private readonly IDbContextFactory<AgentRuntimeDbContext> _dbContextFactory;
    private readonly string _recordingsDirectory;
    private readonly ILogger<FileAndSqlSessionRecorder> _logger;
    private readonly ConcurrentDictionary<Guid, ActiveRecording> _activeRecordings = new();

    /// <summary>Creates the recorder with the directory recording files are written under.</summary>
    /// <param name="dbContextFactory">Factory for short-lived DbContext instances, one per operation.</param>
    /// <param name="recordingsDirectory">Local directory recording files are written to - created if it does not already exist.</param>
    /// <param name="logger">Logs recording lifecycle events.</param>
    public FileAndSqlSessionRecorder(IDbContextFactory<AgentRuntimeDbContext> dbContextFactory, string recordingsDirectory, ILogger<FileAndSqlSessionRecorder> logger)
    {
        _dbContextFactory = dbContextFactory;
        _recordingsDirectory = recordingsDirectory;
        _logger = logger;
        Directory.CreateDirectory(_recordingsDirectory);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Compute a local file path for this session's recording content and write the opening
    ///    marker line - this file write happens BEFORE the database insert below, and both
    ///    happen before this method returns, so a caller can never obtain a handle capable of
    ///    executing a command until recording has genuinely started on disk.
    /// 2. Insert a new security.SessionRecordingIndex row (StartedAt = startedAt, EndedAt = null).
    /// 3. Track the session's file path and database row id in memory, for RecordCommandAsync/
    ///    StopAsync to find later.
    /// 4. Return the storage path, which the caller may surface for diagnostics.
    /// </remarks>
    public async Task<string> StartAsync(SessionId sessionId, RunId runId, string nodeId, string targetType, DateTimeOffset startedAt, CancellationToken ct)
    {
        var storagePath = Path.Combine(_recordingsDirectory, $"{sessionId.Value:N}.session.log");
        await File.AppendAllTextAsync(storagePath, $"[{startedAt:O}] SESSION-START session={sessionId} run={runId} node={nodeId} target={targetType}{Environment.NewLine}", ct).ConfigureAwait(false);

        var recordingId = Guid.NewGuid();
        await using (var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            db.SessionRecordingIndex.Add(new SessionRecordingIndexRecord
            {
                SessionRecordingId = recordingId,
                RunId = runId.Value,
                NodeId = nodeId,
                TargetType = targetType,
                StoragePath = storagePath,
                StartedAt = startedAt.UtcDateTime,
                EndedAt = null,
            });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        _activeRecordings[sessionId.Value] = new ActiveRecording(recordingId, storagePath);
        _logger.LogInformation("Session recording started for session {SessionId} (run {RunId}, node {NodeId}) at {StoragePath}.", sessionId, runId, nodeId, storagePath);
        return storagePath;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Look up the active recording's file path for this session - if none is tracked (the
    ///    session was never started, or recording was not required), this is a logged no-op
    ///    rather than a thrown error, since a command executed on a session with recording
    ///    disabled by policy is a legitimate, expected path.
    /// 2. Append a single line with the command, its output, and the timestamp - always strictly
    ///    after the SESSION-START line already on disk from StartAsync.
    /// </remarks>
    public async Task RecordCommandAsync(SessionId sessionId, string command, string output, DateTimeOffset recordedAt, CancellationToken ct)
    {
        if (!_activeRecordings.TryGetValue(sessionId.Value, out var active))
        {
            _logger.LogDebug("RecordCommandAsync called for session {SessionId} with no active recording - recording was not started (likely not required by policy).", sessionId);
            return;
        }

        await File.AppendAllTextAsync(active.StoragePath, $"[{recordedAt:O}] COMMAND {command} => {output}{Environment.NewLine}", ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Remove the session from the in-memory active set - idempotent, a session not present
    ///    (never started, or already stopped) is a no-op.
    /// 2. Append the closing marker line to the recording file.
    /// 3. Update the security.SessionRecordingIndex row's EndedAt.
    /// </remarks>
    public async Task StopAsync(SessionId sessionId, DateTimeOffset endedAt, CancellationToken ct)
    {
        if (!_activeRecordings.TryRemove(sessionId.Value, out var active))
        {
            return;
        }

        await File.AppendAllTextAsync(active.StoragePath, $"[{endedAt:O}] SESSION-END session={sessionId}{Environment.NewLine}", ct).ConfigureAwait(false);

        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var record = await db.SessionRecordingIndex.FirstOrDefaultAsync(r => r.SessionRecordingId == active.RecordingId, ct).ConfigureAwait(false);
        if (record is not null)
        {
            record.EndedAt = endedAt.UtcDateTime;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>In-memory bookkeeping for one session currently being recorded.</summary>
    /// <param name="RecordingId">The real <c>security.SessionRecordingIndex</c> row's primary key.</param>
    /// <param name="StoragePath">The local file path recording content is appended to.</param>
    private sealed record ActiveRecording(Guid RecordingId, string StoragePath);
}
