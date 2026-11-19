// File: ImportRateLimiter.cs
// WA-F11 (build-connection-wizard part A review, closed in part B): a per-user rate limit on the FILE import routes (import/preview, import/openapi, import/postman, import/manifest), like the
// limit the import-by-URL route already has (10 per user per rolling 10 minutes, code IMPORT_RATE_LIMITED, HTTP 429). A file import is parsed in this host (no outbound call, no row for a
// preview), so the limit is an in-memory sliding window per (tenant, user) in a singleton: it bounds the CPU a single user can spend on the offline parsers and validators. It is per host process
// (a restart or a second instance has its own window), which is acceptable for a CPU guard; it protects nothing that needs a global count. Pure: no I/O, the clock is injectable.

using System.Collections.Concurrent;
using AgentPlatform.AgentCatalog.Domain.Exceptions;

namespace AgentPlatform.AgentCatalog.Application.Connectors;

/// <summary>A sliding-window limit on file imports per user.</summary>
public sealed class ImportRateLimiter
{
    /// <summary>File imports one user may make per window.</summary>
    public const int MaxPerWindow = 10;

    /// <summary>The window length.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<(Guid TenantId, Guid UserId), Queue<DateTimeOffset>> _hits = new();
    private readonly TimeProvider _clock;

    /// <summary>Creates the limiter.</summary>
    /// <param name="clock">The clock (tests control it); null uses the system clock.</param>
    public ImportRateLimiter(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;

    /// <summary>Counts one import for a user and refuses it when the user has already made the limit within the window.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <exception cref="ConnectorRateLimitedException">The user made 10 file imports in the last 10 minutes (code IMPORT_RATE_LIMITED).</exception>
    /// <remarks>Steps: under the user's own lock drop hits older than the window; refuse when the limit is reached (the refused attempt is not counted); otherwise record this hit.</remarks>
    public void Hit(Guid tenantId, Guid userId)
    {
        var now = _clock.GetUtcNow();
        var queue = _hits.GetOrAdd((tenantId, userId), _ => new Queue<DateTimeOffset>());
        lock (queue)
        {
            while (queue.Count > 0 && now - queue.Peek() > Window)
            {
                queue.Dequeue();
            }

            if (queue.Count >= MaxPerWindow)
            {
                throw new ConnectorRateLimitedException("IMPORT_RATE_LIMITED");
            }

            queue.Enqueue(now);
        }
    }
}
