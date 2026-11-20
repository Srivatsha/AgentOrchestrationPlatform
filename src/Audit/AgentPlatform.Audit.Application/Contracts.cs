// File: Contracts.cs
// The audit seams and the models they exchange.
//   IAuditWriter               append ONE event; returns when it is durably written; throws AuditWriteException when it is not.
//   IAuditReader               query stored events (the Admin read API's port); tenant filtering is the caller's contract, enforced by the API.
//   IAuditVerifier             recompute the hash chain over a range and report the first broken row.
//   IAuditPurgeJob             the one governed way rows leave the table (old end of the chain only), writing its own audit event.
//   IAuditCallerContextAccessor  the ambient caller context (HTTP request, job scope, or the system fallback).
//   IAuditCoalescingWriter     writes high-volume failure events once per key and window (never throws).
//   IAuditBackgroundSink       fire-and-forget through a bounded in-memory buffer (start-up events; never blocks, never throws).
//   IAuditStore                the storage port the services above sit on (the SQL implementation lives in Infrastructure).

using AgentPlatform.Audit.Domain;

namespace AgentPlatform.Audit.Application;

/// <summary>Appends audit events.</summary>
public interface IAuditWriter
{
    /// <summary>Validates, completes and durably appends one event.</summary>
    /// <param name="auditEvent">The event.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the row is committed.</returns>
    /// <exception cref="AuditWriteException">The event was refused (catalog, secret guard) or could not be written.</exception>
    Task AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default);
}

/// <summary>Writes an event without blocking the caller, through a bounded buffer that survives a database that is not up yet.</summary>
public interface IAuditBackgroundSink
{
    /// <summary>Queues an event for writing. Never throws and never blocks; when the buffer is full the oldest queued event is dropped and counted.</summary>
    /// <param name="auditEvent">The event.</param>
    void Enqueue(AuditEvent auditEvent);
}

/// <summary>Writes the same failure once per key and window instead of once per occurrence.</summary>
public interface IAuditCoalescingWriter
{
    /// <summary>Writes the event now when its key has no open window, otherwise counts it for the window's summary row. Never throws.</summary>
    /// <param name="auditEvent">The event.</param>
    /// <param name="key">The coalescing key (for example the source address and the reason).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task AppendCoalescedAsync(AuditEvent auditEvent, string key, CancellationToken cancellationToken = default);

    /// <summary>Writes the summary rows of windows that have closed with suppressed occurrences.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task FlushAsync(CancellationToken cancellationToken = default);
}

/// <summary>Gives the ambient caller context.</summary>
public interface IAuditCallerContextAccessor
{
    /// <summary>Gets the effective context: an explicit scope, else the current HTTP request's, else the system fallback. Never null.</summary>
    AuditCallerContext Current { get; }

    /// <summary>Makes <paramref name="context"/> the ambient context of the current async flow until disposed (a background job's identity).</summary>
    /// <param name="context">The context to use.</param>
    /// <returns>A scope; dispose to restore the previous one.</returns>
    IDisposable Use(AuditCallerContext context);
}

/// <summary>Filters of an audit query.</summary>
public sealed record AuditQuery
{
    /// <summary>Gets the tenant to read. The Admin API always sets it from the validated token; null (all tenants) is for tests and tooling.</summary>
    public Guid? TenantId { get; init; }

    /// <summary>Gets the category filter.</summary>
    public string? Category { get; init; }

    /// <summary>Gets the event type filter.</summary>
    public string? EventType { get; init; }

    /// <summary>Gets the earliest time (inclusive).</summary>
    public DateTime? FromUtc { get; init; }

    /// <summary>Gets the latest time (exclusive).</summary>
    public DateTime? ToUtc { get; init; }

    /// <summary>Gets the service client id filter.</summary>
    public string? ClientId { get; init; }

    /// <summary>Gets the user id filter.</summary>
    public Guid? UserId { get; init; }

    /// <summary>Gets the outcome filter.</summary>
    public AuditOutcome? Outcome { get; init; }

    /// <summary>Gets the run id filter.</summary>
    public Guid? RunId { get; init; }

    /// <summary>Gets the project id filter (build-platform-audit).</summary>
    public Guid? ProjectId { get; init; }

    /// <summary>Gets the caller principal type filter (build-platform-audit).</summary>
    public AuditPrincipalType? PrincipalType { get; init; }

    /// <summary>Gets the cursor: only rows with a sequence below this are returned (newest first).</summary>
    public long? BeforeSequence { get; init; }

    /// <summary>Gets the page size; clamped to 1..<see cref="MaxPageSize"/>.</summary>
    public int PageSize { get; init; } = 50;

    /// <summary>The hard maximum page size.</summary>
    public const int MaxPageSize = 200;
}

/// <summary>A page of events, newest first.</summary>
/// <param name="Items">The rows.</param>
/// <param name="NextCursor">The sequence to pass as BeforeSequence for the next page, or null at the end.</param>
public sealed record AuditPage(IReadOnlyList<AuditRecord> Items, long? NextCursor);

/// <summary>Reads stored events.</summary>
public interface IAuditReader
{
    /// <summary>Reads one page.</summary>
    /// <param name="query">The filters.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The page.</returns>
    Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken cancellationToken = default);
}

/// <summary>A sequence range to verify; both ends optional.</summary>
/// <param name="FromSequence">The first sequence to check (default: the oldest remaining row).</param>
/// <param name="ToSequence">The last sequence to check (default: the newest).</param>
public sealed record AuditVerifyRange(long? FromSequence = null, long? ToSequence = null);

/// <summary>How the chain is broken.</summary>
public enum AuditBreak
{
    /// <summary>No break.</summary>
    None = 0,

    /// <summary>A row's stored hash differs from the recomputed one (an edit, or a swapped position).</summary>
    HashMismatch = 1,

    /// <summary>A row's PrevHash is not the previous row's hash.</summary>
    PrevHashMismatch = 2,

    /// <summary>The sequence skips a number (a row deleted from the middle).</summary>
    SequenceGap = 3,

    /// <summary>The oldest remaining row does not follow the purge anchor.</summary>
    AnchorMismatch = 4,
}

/// <summary>The outcome of a verification.</summary>
/// <param name="Ok">True when no break was found.</param>
/// <param name="RowsChecked">How many rows were recomputed.</param>
/// <param name="FirstBrokenSequence">The sequence of the first broken row.</param>
/// <param name="Break">The kind of break.</param>
public sealed record AuditVerificationResult(bool Ok, long RowsChecked, long? FirstBrokenSequence, AuditBreak Break);

/// <summary>Recomputes the chain.</summary>
public interface IAuditVerifier
{
    /// <summary>Verifies a range.</summary>
    /// <param name="range">The range.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The result.</returns>
    Task<AuditVerificationResult> VerifyAsync(AuditVerifyRange range, CancellationToken cancellationToken = default);
}

/// <summary>What a purge removed.</summary>
/// <param name="RowsPurged">How many rows were deleted.</param>
/// <param name="FromUtc">The earliest purged time.</param>
/// <param name="ToUtc">The latest purged time.</param>
/// <param name="AnchorSequence">The last purged sequence (the new anchor).</param>
/// <param name="AnchorHash">The last purged row's hash (the new anchor), hex.</param>
public sealed record AuditPurgeResult(long RowsPurged, DateTime? FromUtc, DateTime? ToUtc, long? AnchorSequence, string? AnchorHash);

/// <summary>The governed purge.</summary>
public interface IAuditPurgeJob
{
    /// <summary>Deletes rows older than the retention from the old end of the chain, anchors the chain and writes its own audit event.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What was removed.</returns>
    Task<AuditPurgeResult> RunAsync(CancellationToken cancellationToken = default);
}

/// <summary>The purge anchor: where the verifiable chain now starts.</summary>
/// <param name="ChainId">The chain.</param>
/// <param name="PurgedThroughSequence">The last purged sequence.</param>
/// <param name="PurgedThroughHash">The hash of that row.</param>
public sealed record AuditAnchor(int ChainId, long PurgedThroughSequence, byte[] PurgedThroughHash);

/// <summary>The storage port.</summary>
public interface IAuditStore
{
    /// <summary>Appends a draft to the chain under the chain lock and returns the sealed record.</summary>
    /// <param name="draft">The draft.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The stored record.</returns>
    /// <exception cref="AuditWriteException">StoreFailure or Timeout.</exception>
    Task<AuditRecord> AppendAsync(AuditRecordDraft draft, CancellationToken cancellationToken);

    /// <summary>Reads a page of events.</summary>
    /// <param name="query">The filters.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The page.</returns>
    Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken cancellationToken);

    /// <summary>Streams chain rows in sequence order in a range.</summary>
    /// <param name="chainId">The chain.</param>
    /// <param name="fromSequence">The first sequence, or null for the oldest remaining.</param>
    /// <param name="toSequence">The last sequence, or null for the newest.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The rows.</returns>
    IAsyncEnumerable<AuditRecord> ReadChainAsync(int chainId, long? fromSequence, long? toSequence, CancellationToken cancellationToken);

    /// <summary>Gets the latest purge anchor of a chain.</summary>
    /// <param name="chainId">The chain.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The anchor, or null when nothing was ever purged.</returns>
    Task<AuditAnchor?> GetAnchorAsync(int chainId, CancellationToken cancellationToken);

    /// <summary>Purges the old end of the chain and appends the purge's own event in ONE transaction.</summary>
    /// <param name="cutoffUtc">Rows older than this go.</param>
    /// <param name="buildEvent">Builds the AuditPurged event from the purge result (only called when rows were purged).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What was removed, and the sealed purge event (null when nothing was purged).</returns>
    Task<(AuditPurgeResult Result, AuditRecord? PurgeEvent)> PurgeAsync(DateTime cutoffUtc, Func<AuditPurgeResult, AuditRecordDraft> buildEvent, CancellationToken cancellationToken);
}
