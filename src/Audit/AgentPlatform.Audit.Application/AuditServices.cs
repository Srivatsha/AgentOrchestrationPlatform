// File: AuditServices.cs
// The services behind the seams:
//   AuditMetrics            counters on System.Diagnostics.Metrics ("AgentPlatform.Audit"); labels are category, event type and reason names only.
//   AuditDraftFactory       validates an event against the catalog, merges the caller context, cleans and truncates every column to its width.
//   AuditRecordLogger       emits ONE structured log event per stored record on the "AgentPlatform.Audit" logger (a SIEM collects it): the non-secret columns
//                           and only the attribute values the catalog marks Loggable.
//   AuditWriter             IAuditWriter: draft, store, log, count.
//   AuditVerifier           IAuditVerifier: streams the chain, recomputes every hash, reports the first broken row.
//   AuditPurgeJob           IAuditPurgeJob: computes the cutoff from retention, runs the store's governed purge, logs the purge event.
//   AuditCoalescingWriter   IAuditCoalescingWriter: one row per key and window plus one summary row for what the window suppressed. A sustained flood loses no count (a closed window is summarised before a new one opens) and a global per-window cap bounds the immediate rows (CC-F03, CC-F04).

using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;
using AgentPlatform.Audit.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Audit.Application;

/// <summary>The audit component's counters.</summary>
public static class AuditMetrics
{
    /// <summary>The meter name.</summary>
    public const string MeterName = "AgentPlatform.Audit";

    private static readonly Meter Meter = new(MeterName);

    /// <summary>Rows written.</summary>
    public static readonly Counter<long> Written = Meter.CreateCounter<long>("audit.events.written");

    /// <summary>Writes that failed in the store.</summary>
    public static readonly Counter<long> WriteFailures = Meter.CreateCounter<long>("audit.write.failures");

    /// <summary>Events refused by the catalog or the secret guard.</summary>
    public static readonly Counter<long> Refused = Meter.CreateCounter<long>("audit.events.refused");

    /// <summary>Buffered events dropped because the buffer was full.</summary>
    public static readonly Counter<long> Dropped = Meter.CreateCounter<long>("audit.buffer.dropped");

    /// <summary>Occurrences suppressed by coalescing.</summary>
    public static readonly Counter<long> Coalesced = Meter.CreateCounter<long>("audit.events.coalesced");
}

/// <summary>Turns an event into a validated, merged, truncated draft.</summary>
public sealed class AuditDraftFactory
{
    private readonly AuditEventTypeCatalog _catalog;
    private readonly IAuditCallerContextAccessor _context;
    private readonly TimeProvider _time;

    /// <summary>Creates the factory.</summary>
    /// <param name="catalog">The allow-list catalog.</param>
    /// <param name="context">The ambient caller context.</param>
    /// <param name="time">The clock.</param>
    public AuditDraftFactory(AuditEventTypeCatalog catalog, IAuditCallerContextAccessor context, TimeProvider time)
    {
        _catalog = catalog;
        _context = context;
        _time = time;
    }

    /// <summary>Builds the draft.</summary>
    /// <param name="e">The event.</param>
    /// <returns>The draft and its loggable attributes.</returns>
    /// <exception cref="AuditWriteException">The catalog or the guard refused the event.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Validate against the catalog (type, category, attribute names, kinds, lengths, secret guard).
    /// 2. Take the caller context: the event's own, else the ambient one.
    /// 3. Merge (the event's tenant wins over the context's), strip control characters and truncate every text column to its width.
    /// 4. Stamp the time (UTC, 100 ns) and a fresh event id.
    /// </remarks>
    public AuditRecordDraft Build(AuditEvent e)
    {
        var validated = _catalog.Validate(e);
        var c = e.Caller ?? _context.Current;
        var occurred = (e.OccurredAt ?? _time.GetUtcNow()).UtcDateTime;
        var template = new AuditRecord
        {
            EventId = Guid.NewGuid(),
            OccurredAtUtc = new DateTime(occurred.Ticks, DateTimeKind.Utc),
            Category = e.Category,
            EventType = e.EventType,
            Outcome = e.Outcome.ToString(),
            ReasonCode = AuditFieldLimits.Clean(e.ReasonCode, AuditFieldLimits.ReasonCode),
            CorrelationId = AuditFieldLimits.Clean(c.CorrelationId, AuditFieldLimits.CorrelationId),
            TraceId = AuditFieldLimits.Clean(c.TraceId, AuditFieldLimits.TraceId),
            TenantId = e.TenantId ?? c.TenantId,
            ProjectId = e.ProjectId,
            RunId = e.RunId,
            WorkflowId = e.WorkflowId,
            WorkflowVersionId = e.WorkflowVersionId,
            NodeId = AuditFieldLimits.Clean(e.NodeId, AuditFieldLimits.Identifier),
            PrincipalType = c.PrincipalType.ToString(),
            ServiceAccountId = c.ServiceAccountId,
            ClientId = AuditFieldLimits.Clean(c.ClientId, AuditFieldLimits.ClientId),
            UserId = c.UserId,
            PersonaAtTime = AuditFieldLimits.Clean(c.PersonaAtTime, AuditFieldLimits.Persona),
            TokenId = AuditFieldLimits.Clean(c.TokenId, AuditFieldLimits.Identifier),
            TokenIssuer = AuditFieldLimits.Clean(c.TokenIssuer, AuditFieldLimits.TokenClaim),
            TokenAudience = AuditFieldLimits.Clean(c.TokenAudience, AuditFieldLimits.TokenClaim),
            CallerIp = AuditFieldLimits.Clean(c.CallerIp, AuditFieldLimits.Ip),
            ForwardedFor = AuditFieldLimits.Clean(c.ForwardedFor, AuditFieldLimits.Forwarded),
            CallerHostReported = AuditFieldLimits.Clean(c.CallerHostReported, AuditFieldLimits.Host),
            UserAgent = AuditFieldLimits.Clean(c.UserAgent, AuditFieldLimits.UserAgent),
            CalledMachine = AuditFieldLimits.Clean(c.CalledMachine, AuditFieldLimits.Host),
            CalledProcessId = c.CalledProcessId,
            CalledService = AuditFieldLimits.Clean(c.CalledService, AuditFieldLimits.Service),
            CalledServiceVersion = AuditFieldLimits.Clean(c.CalledServiceVersion, AuditFieldLimits.ServiceVersion),
            CalledEndpoint = AuditFieldLimits.Clean(c.CalledEndpoint, AuditFieldLimits.Endpoint),
            TargetSystem = AuditFieldLimits.Clean(e.TargetSystem, AuditFieldLimits.Identifier),
            TargetType = AuditFieldLimits.Clean(e.TargetType, AuditFieldLimits.Short),
            ScopeName = AuditFieldLimits.Clean(e.ScopeName, AuditFieldLimits.ScopeName),
            Role = AuditFieldLimits.Clean(e.Role, AuditFieldLimits.Identifier),
            LeaseId = e.LeaseId,
            RequestedTtlSeconds = e.RequestedTtlSeconds,
            GrantedTtlSeconds = e.GrantedTtlSeconds,
            VaultProvider = AuditFieldLimits.Clean(e.VaultProvider, AuditFieldLimits.Short),
            DurationMs = e.DurationMs,
            AttributesJson = validated.AttributesJson,
        };
        return new AuditRecordDraft(template, validated.Loggable);
    }
}

/// <summary>Emits the structured log event for a stored record.</summary>
public sealed class AuditRecordLogger
{
    /// <summary>The logger name a SIEM filters on.</summary>
    public const string LoggerName = "AgentPlatform.Audit";

    private readonly ILogger _logger;

    /// <summary>Creates the logger.</summary>
    /// <param name="loggerFactory">The factory (NLog behind it).</param>
    public AuditRecordLogger(ILoggerFactory loggerFactory)
    {
        _logger = loggerFactory.CreateLogger(LoggerName);
    }

    /// <summary>Logs one record.</summary>
    /// <param name="record">The stored record.</param>
    /// <param name="loggable">The loggable attribute values.</param>
    /// <remarks>
    /// Steps:
    /// 1. Build the property list from the non-secret columns (never the hashes' inputs beyond the hash itself, never the attributes JSON).
    /// 2. Add each loggable attribute as "attr.&lt;name&gt;".
    /// 3. Emit at Information (Warning for a Denied or Error outcome) as structured state NLog turns into event properties. A logging failure is swallowed:
    ///    the row is already stored.
    /// </remarks>
    public void Log(AuditRecord record, IReadOnlyDictionary<string, object> loggable)
    {
        try
        {
            var props = new List<KeyValuePair<string, object?>>
            {
                new("audit.sequence", record.Sequence),
                new("audit.event_id", record.EventId),
                new("audit.occurred_at", record.OccurredAtUtc.ToString("O", CultureInfo.InvariantCulture)),
                new("audit.category", record.Category),
                new("audit.event_type", record.EventType),
                new("audit.outcome", record.Outcome),
                new("audit.reason_code", record.ReasonCode),
                new("audit.correlation_id", record.CorrelationId),
                new("audit.trace_id", record.TraceId),
                new("audit.tenant_id", record.TenantId),
                new("audit.project_id", record.ProjectId),
                new("audit.run_id", record.RunId),
                new("audit.workflow_id", record.WorkflowId),
                new("audit.workflow_version_id", record.WorkflowVersionId),
                new("audit.node_id", record.NodeId),
                new("audit.principal_type", record.PrincipalType),
                new("audit.service_account_id", record.ServiceAccountId),
                new("audit.client_id", record.ClientId),
                new("audit.user_id", record.UserId),
                new("audit.persona_at_time", record.PersonaAtTime),
                new("audit.token_id", record.TokenId),
                new("audit.token_issuer", record.TokenIssuer),
                new("audit.token_audience", record.TokenAudience),
                new("audit.caller_ip", record.CallerIp),
                new("audit.forwarded_for", record.ForwardedFor),
                new("audit.caller_host_reported", record.CallerHostReported),
                new("audit.user_agent", record.UserAgent),
                new("audit.called_machine", record.CalledMachine),
                new("audit.called_process_id", record.CalledProcessId),
                new("audit.called_service", record.CalledService),
                new("audit.called_service_version", record.CalledServiceVersion),
                new("audit.called_endpoint", record.CalledEndpoint),
                new("audit.target_system", record.TargetSystem),
                new("audit.target_type", record.TargetType),
                new("audit.scope_name", record.ScopeName),
                new("audit.role", record.Role),
                new("audit.lease_id", record.LeaseId),
                new("audit.requested_ttl_seconds", record.RequestedTtlSeconds),
                new("audit.granted_ttl_seconds", record.GrantedTtlSeconds),
                new("audit.vault_provider", record.VaultProvider),
                new("audit.duration_ms", record.DurationMs),
                new("audit.hash", Convert.ToHexString(record.Hash)),
            };
            foreach (var (name, value) in loggable)
            {
                props.Add(new KeyValuePair<string, object?>("attr." + name, value));
            }

            var level = record.Outcome == nameof(AuditOutcome.Granted) ? LogLevel.Information : LogLevel.Warning;
            _logger.Log(level, default, (IReadOnlyList<KeyValuePair<string, object?>>)props, null, static (state, _) => FormatLine(state));
        }
        catch (Exception)
        {
            // The row is stored; a failing log target must not fail the audited operation.
        }
    }

    private static string FormatLine(IReadOnlyList<KeyValuePair<string, object?>> state)
    {
        string Get(string key) => state.FirstOrDefault(p => p.Key == key).Value?.ToString() ?? "-";
        return $"audit {Get("audit.category")}/{Get("audit.event_type")} outcome={Get("audit.outcome")} reason={Get("audit.reason_code")} seq={Get("audit.sequence")}";
    }
}

/// <summary>The IAuditWriter implementation.</summary>
public sealed class AuditWriter : IAuditWriter
{
    private readonly AuditDraftFactory _factory;
    private readonly IAuditStore _store;
    private readonly AuditRecordLogger _logger;

    /// <summary>Creates the writer.</summary>
    /// <param name="factory">Builds drafts.</param>
    /// <param name="store">The chain store.</param>
    /// <param name="logger">The structured record logger.</param>
    public AuditWriter(AuditDraftFactory factory, IAuditStore store, AuditRecordLogger logger)
    {
        _factory = factory;
        _store = store;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build the draft; a refusal is counted and thrown as AuditWriteException(Refused).
    /// 2. Append through the store (chain lock, hash, commit); a failure is counted and thrown as AuditWriteException.
    /// 3. After the commit emit the structured log line and count the write.
    /// </remarks>
    public async Task AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        AuditRecordDraft draft;
        try
        {
            draft = _factory.Build(auditEvent);
        }
        catch (AuditWriteException)
        {
            AuditMetrics.Refused.Add(1, new KeyValuePair<string, object?>("event_type", auditEvent.EventType.Length <= 100 ? auditEvent.EventType : "oversized"));
            throw;
        }

        AuditRecord stored;
        try
        {
            stored = await _store.AppendAsync(draft, cancellationToken).ConfigureAwait(false);
        }
        catch (AuditWriteException)
        {
            AuditMetrics.WriteFailures.Add(1, new KeyValuePair<string, object?>("event_type", auditEvent.EventType));
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AuditMetrics.WriteFailures.Add(1, new KeyValuePair<string, object?>("event_type", auditEvent.EventType));
            throw new AuditWriteException(AuditWriteFailure.StoreFailure, "The audit event could not be written.", ex);
        }

        AuditMetrics.Written.Add(1, new KeyValuePair<string, object?>("category", stored.Category), new KeyValuePair<string, object?>("outcome", stored.Outcome));
        _logger.Log(stored, draft.Loggable);
    }
}

/// <summary>The IAuditVerifier implementation.</summary>
public sealed class AuditVerifier : IAuditVerifier
{
    /// <summary>The id of the one global chain (the default of <see cref="AuditOptions.ChainId"/>).</summary>
    public const int GlobalChainId = 1;

    private readonly IAuditStore _store;
    private readonly int _chainId;

    /// <summary>Creates the verifier.</summary>
    /// <param name="store">The chain store.</param>
    /// <param name="options">The settings (which chain to verify).</param>
    public AuditVerifier(IAuditStore store, AuditOptions options)
    {
        _store = store;
        _chainId = options.ChainId;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read the purge anchor. The first row checked must follow it: sequence = anchor + 1 and PrevHash = anchor hash (when the range starts at
    ///    the oldest remaining row).
    /// 2. Stream rows in sequence order. For each: a sequence that skips a number is a SequenceGap; a PrevHash that is not the previous row's stored hash
    ///    is a PrevHashMismatch; a stored hash that differs from the recomputed one is a HashMismatch. The first break ends the run.
    /// 3. When the range starts mid-chain the first row's PrevHash is trusted as the starting link (its own hash is still recomputed).
    /// </remarks>
    public async Task<AuditVerificationResult> VerifyAsync(AuditVerifyRange range, CancellationToken cancellationToken = default)
    {
        var anchor = await _store.GetAnchorAsync(_chainId, cancellationToken).ConfigureAwait(false);
        long checkedRows = 0;
        AuditRecord? previous = null;
        var first = true;
        await foreach (var row in _store.ReadChainAsync(_chainId, range.FromSequence, range.ToSequence, cancellationToken).ConfigureAwait(false))
        {
            if (first)
            {
                first = false;
                var startsAtOldest = range.FromSequence is null || (anchor is not null && range.FromSequence.Value <= anchor.PurgedThroughSequence + 1) || (anchor is null && range.FromSequence.Value <= 1);
                if (startsAtOldest)
                {
                    var expectedSequence = anchor is null ? 1 : anchor.PurgedThroughSequence + 1;
                    var expectedPrev = anchor?.PurgedThroughHash ?? AuditHashing.Genesis;
                    if (row.Sequence != expectedSequence)
                    {
                        return new AuditVerificationResult(false, checkedRows, row.Sequence, anchor is null ? AuditBreak.SequenceGap : AuditBreak.AnchorMismatch);
                    }

                    if (!row.PrevHash.AsSpan().SequenceEqual(expectedPrev))
                    {
                        return new AuditVerificationResult(false, checkedRows, row.Sequence, anchor is null ? AuditBreak.PrevHashMismatch : AuditBreak.AnchorMismatch);
                    }
                }
            }
            else if (previous is not null)
            {
                if (row.Sequence != previous.Sequence + 1)
                {
                    return new AuditVerificationResult(false, checkedRows, previous.Sequence + 1, AuditBreak.SequenceGap);
                }

                if (!row.PrevHash.AsSpan().SequenceEqual(previous.Hash))
                {
                    return new AuditVerificationResult(false, checkedRows, row.Sequence, AuditBreak.PrevHashMismatch);
                }
            }

            var recomputed = AuditHashing.Compute(row.PrevHash, row);
            if (!recomputed.AsSpan().SequenceEqual(row.Hash))
            {
                return new AuditVerificationResult(false, checkedRows, row.Sequence, AuditBreak.HashMismatch);
            }

            checkedRows++;
            previous = row;
        }

        return new AuditVerificationResult(true, checkedRows, null, AuditBreak.None);
    }
}

/// <summary>The IAuditPurgeJob implementation.</summary>
public sealed class AuditPurgeJob : IAuditPurgeJob
{
    private readonly IAuditStore _store;
    private readonly AuditDraftFactory _factory;
    private readonly AuditRecordLogger _logger;
    private readonly AuditOptions _options;
    private readonly TimeProvider _time;

    /// <summary>Creates the job.</summary>
    /// <param name="store">The chain store.</param>
    /// <param name="factory">Builds the purge's own event.</param>
    /// <param name="logger">The structured record logger.</param>
    /// <param name="options">The retention settings.</param>
    /// <param name="time">The clock.</param>
    public AuditPurgeJob(IAuditStore store, AuditDraftFactory factory, AuditRecordLogger logger, AuditOptions options, TimeProvider time)
    {
        _store = store;
        _factory = factory;
        _logger = logger;
        _options = options;
        _time = time;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Re-check the retention floor (30 days) and compute the cutoff = now - RetentionDays.
    /// 2. The store deletes rows older than the cutoff from the OLD END of the chain only, stores the new anchor and appends the AuditPurged event in the
    ///    same transaction (the event names the count, the from/to times and the anchor hash).
    /// 3. Log the purge event as a structured record. Nothing is written when no row was old enough.
    /// </remarks>
    public async Task<AuditPurgeResult> RunAsync(CancellationToken cancellationToken = default)
    {
        _options.Validate();
        var cutoff = _time.GetUtcNow().UtcDateTime.AddDays(-_options.RetentionDays);
        var (result, purgeEvent) = await _store.PurgeAsync(cutoff, BuildEvent, cancellationToken).ConfigureAwait(false);
        if (purgeEvent is not null)
        {
            _logger.Log(purgeEvent, new Dictionary<string, object> { ["purged"] = (int)Math.Min(int.MaxValue, result.RowsPurged) });
        }

        return result;
    }

    private AuditRecordDraft BuildEvent(AuditPurgeResult r) => _factory.Build(new AuditEvent
    {
        Category = AuditEventTypes.AuditCategory,
        EventType = AuditEventTypes.AuditPurged,
        Outcome = AuditOutcome.Granted,
        Attributes = new Dictionary<string, object?>
        {
            ["purgedCount"] = (int)Math.Min(int.MaxValue, r.RowsPurged),
            ["fromUtc"] = r.FromUtc?.ToString("O", CultureInfo.InvariantCulture),
            ["toUtc"] = r.ToUtc?.ToString("O", CultureInfo.InvariantCulture),
            ["anchorSequence"] = (int)Math.Min(int.MaxValue, r.AnchorSequence ?? 0),
            ["anchorHash"] = r.AnchorHash,
            ["retentionDays"] = _options.RetentionDays,
        },
    });
}

/// <summary>The IAuditCoalescingWriter implementation.</summary>
public sealed class AuditCoalescingWriter : IAuditCoalescingWriter
{
    private const int MaxKeys = 10_000;

    /// <summary>The reason code of the global summary row of occurrences the per-window cap kept out of the table.</summary>
    public const string CappedReasonCode = "GlobalCapExceeded";

    private sealed class Window
    {
        public DateTimeOffset OpenedAt;
        public int Suppressed;
        public AuditEvent Template = default!;

        /// <summary>Set (under the window's lock) once the window was closed and its count taken; a thread that finds it must start over on a fresh window.</summary>
        public bool Retired;
    }

    private readonly IAuditWriter _writer;
    private readonly AuditOptions _options;
    private readonly TimeProvider _time;
    private readonly Microsoft.Extensions.Logging.ILogger<AuditCoalescingWriter> _logger;
    private readonly IAuditCallerContextAccessor _context;
    private readonly ConcurrentDictionary<string, Window> _windows = new(StringComparer.Ordinal);

    // The global cap (CC-F04): immediate rows written in the current global window, and what was kept out of the table beyond the cap.
    private readonly object _globalGate = new();
    private DateTimeOffset _globalOpenedAt = DateTimeOffset.MinValue;
    private int _globalImmediate;
    private int _globalCapped;
    private AuditEvent? _globalCappedTemplate;

    /// <summary>Creates the coalescing writer.</summary>
    /// <param name="writer">The underlying writer.</param>
    /// <param name="options">The window length.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Logs a failed write (event type and exception type only).</param>
    /// <param name="context">The ambient caller context, captured when the event arrives so a later summary row keeps the original caller.</param>
    public AuditCoalescingWriter(IAuditWriter writer, AuditOptions options, TimeProvider time, Microsoft.Extensions.Logging.ILogger<AuditCoalescingWriter> logger, IAuditCallerContextAccessor context)
    {
        _context = context;
        _writer = writer;
        _options = options;
        _time = time;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. A key whose window is open (younger than the configured window) only counts the occurrence: no row, no write.
    /// 2. A key with no open window, or whose window closed, needs an IMMEDIATE row. The global per-window cap is asked first: beyond it the occurrence only
    ///    increments one in-memory counter (folded into one global summary row) and touches nothing else, so memory and chain-lock work stay bounded.
    /// 3. When the window closed before the flush ran, its suppressed count is taken under the window's lock and written as a summary row BEFORE the new
    ///    window opens, so no count is lost under a sustained flood (CC-F03). Nothing with a side effect runs inside a dictionary callback.
    /// 4. The first occurrence of a window is always written at once (a denial is visible immediately).
    /// 5. When more than the key limit are open, new keys share one overflow window so an unauthenticated flood cannot grow memory without bound.
    /// 6. A write failure is logged and counted; it never throws (a denial must still be returned).
    /// </remarks>
    public async Task AppendCoalescedAsync(AuditEvent incoming, string key, CancellationToken cancellationToken = default)
    {
        var auditEvent = incoming.Caller is null ? incoming with { Caller = _context.Current } : incoming;
        var now = _time.GetUtcNow();
        var window = TimeSpan.FromSeconds(_options.CoalesceWindowSeconds);
        var effectiveKey = _windows.Count >= MaxKeys && !_windows.ContainsKey(key) ? "overflow" : key;

        AuditEvent? closedSummary = null;
        var write = false;
        while (true)
        {
            if (!_windows.TryGetValue(effectiveKey, out var existing))
            {
                if (!Admit(now, auditEvent, window, out var globalSummary))
                {
                    await WriteGlobalSummaryAsync(globalSummary, cancellationToken).ConfigureAwait(false);
                    return;
                }

                await WriteGlobalSummaryAsync(globalSummary, cancellationToken).ConfigureAwait(false);
                if (_windows.TryAdd(effectiveKey, new Window { OpenedAt = now, Template = auditEvent }))
                {
                    write = true;
                    break;
                }

                RefundImmediate();
                continue;
            }

            var expired = false;
            lock (existing)
            {
                if (existing.Retired)
                {
                    continue;
                }

                expired = now - existing.OpenedAt >= window;
                if (!expired)
                {
                    existing.Suppressed++;
                    break;
                }
            }

            // The window closed and the flush has not run yet. Admit the new immediate row first (cap), then retire the old window exactly once.
            if (!Admit(now, auditEvent, window, out var summary))
            {
                await WriteGlobalSummaryAsync(summary, cancellationToken).ConfigureAwait(false);
                return;
            }

            await WriteGlobalSummaryAsync(summary, cancellationToken).ConfigureAwait(false);
            var retired = false;
            lock (existing)
            {
                if (!existing.Retired)
                {
                    existing.Retired = true;
                    retired = true;
                    if (existing.Suppressed > 0)
                    {
                        closedSummary = SummaryOf(existing.Template, existing.Suppressed);
                    }
                }
            }

            if (!retired)
            {
                RefundImmediate();
                continue;
            }

            _windows.TryRemove(new KeyValuePair<string, Window>(effectiveKey, existing));
            if (_windows.TryAdd(effectiveKey, new Window { OpenedAt = now, Template = auditEvent }))
            {
                write = true;
                break;
            }

            // Another thread opened the replacement first: this occurrence is one more suppressed one of THAT window; its immediate admission is returned.
            RefundImmediate();
            if (_windows.TryGetValue(effectiveKey, out var winner))
            {
                lock (winner)
                {
                    if (!winner.Retired)
                    {
                        winner.Suppressed++;
                    }
                }
            }

            break;
        }

        if (closedSummary is not null)
        {
            await SafeAppendAsync(closedSummary, cancellationToken).ConfigureAwait(false);
        }

        if (!write)
        {
            AuditMetrics.Coalesced.Add(1);
            return;
        }

        await SafeAppendAsync(auditEvent, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. For every window older than the configured length: retire it under its lock (a window already retired by an append is skipped, so a count is
    ///    written exactly once) and remove it.
    /// 2. When it suppressed occurrences, write one summary row of the same event type with the count in the "suppressedCount" attribute.
    /// 3. Write the global summary row of occurrences the immediate-row cap kept out, once its window has closed.
    /// </remarks>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        var window = TimeSpan.FromSeconds(_options.CoalesceWindowSeconds);
        foreach (var (key, w) in _windows.ToArray())
        {
            AuditEvent? summary = null;
            lock (w)
            {
                if (w.Retired || now - w.OpenedAt < window)
                {
                    continue;
                }

                w.Retired = true;
                if (w.Suppressed > 0)
                {
                    summary = SummaryOf(w.Template, w.Suppressed);
                }
            }

            _windows.TryRemove(new KeyValuePair<string, Window>(key, w));
            if (summary is not null)
            {
                await SafeAppendAsync(summary, cancellationToken).ConfigureAwait(false);
            }
        }

        AuditEvent? global = null;
        lock (_globalGate)
        {
            if (_globalCapped > 0 && now - _globalOpenedAt >= window)
            {
                global = TakeGlobalSummary();
            }
        }

        await WriteGlobalSummaryAsync(global, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asks the global per-window cap for one immediate row.</summary>
    /// <param name="now">The current time.</param>
    /// <param name="candidate">The occurrence that wants an immediate row (kept as the template of the capped summary when refused).</param>
    /// <param name="window">The window length.</param>
    /// <param name="summary">The global summary row of the PREVIOUS global window, when this call rolled it over and it had capped occurrences.</param>
    /// <returns>True when the row may be written now; false when the cap is reached (the occurrence was counted instead).</returns>
    private bool Admit(DateTimeOffset now, AuditEvent candidate, TimeSpan window, out AuditEvent? summary)
    {
        summary = null;
        var cap = _options.CoalesceMaxImmediatePerWindow;
        if (cap <= 0)
        {
            return true;
        }

        lock (_globalGate)
        {
            if (now - _globalOpenedAt >= window)
            {
                summary = _globalCapped > 0 ? TakeGlobalSummary() : null;
                _globalOpenedAt = now;
                _globalImmediate = 0;
            }

            if (_globalImmediate >= cap)
            {
                _globalCapped++;
                _globalCappedTemplate ??= candidate;
                AuditMetrics.Coalesced.Add(1);
                return false;
            }

            _globalImmediate++;
            return true;
        }
    }

    /// <summary>Gives back one admitted immediate row that was not used (another thread won the race to open the window).</summary>
    private void RefundImmediate()
    {
        if (_options.CoalesceMaxImmediatePerWindow <= 0)
        {
            return;
        }

        lock (_globalGate)
        {
            if (_globalImmediate > 0)
            {
                _globalImmediate--;
            }
        }
    }

    /// <summary>Takes the capped count and its template (caller holds the global gate) and resets them.</summary>
    /// <returns>The global summary event.</returns>
    private AuditEvent TakeGlobalSummary()
    {
        var template = _globalCappedTemplate!;
        var count = _globalCapped;
        _globalCapped = 0;
        _globalCappedTemplate = null;
        return SummaryOf(template, count) with { ReasonCode = CappedReasonCode };
    }

    /// <summary>Writes the global summary row when there is one.</summary>
    /// <param name="summary">The summary, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private Task WriteGlobalSummaryAsync(AuditEvent? summary, CancellationToken cancellationToken) =>
        summary is null ? Task.CompletedTask : SafeAppendAsync(summary, cancellationToken);

    /// <summary>Builds the summary row of a closed window.</summary>
    /// <param name="template">The first event of the window.</param>
    /// <param name="suppressed">How many occurrences it suppressed.</param>
    /// <returns>The summary event (the same type, with the suppressedCount attribute).</returns>
    private static AuditEvent SummaryOf(AuditEvent template, int suppressed)
    {
        var attributes = new Dictionary<string, object?>(template.Attributes) { ["suppressedCount"] = suppressed };
        return template with { Attributes = attributes, OccurredAt = null };
    }

    private async Task SafeAppendAsync(AuditEvent e, CancellationToken ct)
    {
        try
        {
            await _writer.AppendAsync(e, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("A coalesced audit event of type {EventType} could not be written ({FailureType}).", e.EventType, ex.GetType().Name);
        }
    }
}
