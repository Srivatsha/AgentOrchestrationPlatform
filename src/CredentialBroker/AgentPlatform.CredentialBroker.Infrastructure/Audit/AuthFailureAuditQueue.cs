// File: AuthFailureAuditQueue.cs
// The bounded background queue behind the Broker's authentication-failure audit rows (build-connector-credentials, CC-F04). An UNAUTHENTICATED request must
// never take the audit chain lock on the request thread: grants need that same lock and fail closed when they cannot get it, so a flood of bad tokens
// would otherwise starve legitimate leases. The request only enqueues (a constant-time, lock-free channel write); one background reader hands each item to
// the coalescing writer, which writes the first row per source and window and counts the rest.
//
// Bounded and lossy by design: when the queue is full the OLDEST item is dropped and counted (metric audit.buffer.dropped and a periodic warning), because an
// unauthenticated flood must not grow memory or delay a grant. On shutdown the reader drains what is queued (bounded wait) and flushes the coalescer so the
// suppressed counts reach the table.

namespace AgentPlatform.CredentialBroker.Infrastructure.Audit;

using System.Threading.Channels;

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

/// <summary>Accepts authentication-failure audit events without blocking the request.</summary>
public interface IAuthFailureAuditQueue
{
    /// <summary>Gets how many items were dropped because the queue was full.</summary>
    long Dropped { get; }

    /// <summary>Queues one event; never blocks and never throws.</summary>
    /// <param name="auditEvent">The event (caller context already captured).</param>
    /// <param name="key">The coalescing key (source group and reason).</param>
    void Enqueue(AuditEvent auditEvent, string key);
}

/// <summary>The bounded drop-oldest channel and its single background reader.</summary>
public sealed class AuthFailureAuditQueue : BackgroundService, IAuthFailureAuditQueue
{
    private readonly Channel<(AuditEvent Event, string Key)> _channel;
    private readonly IAuditCoalescingWriter _coalescer;
    private readonly ILogger<AuthFailureAuditQueue> _logger;
    private long _dropped;

    /// <summary>Creates the queue.</summary>
    /// <param name="coalescer">The coalescing writer the reader feeds.</param>
    /// <param name="options">The audit options (the buffer capacity).</param>
    /// <param name="logger">Logs dropped counts (numbers only).</param>
    public AuthFailureAuditQueue(IAuditCoalescingWriter coalescer, AuditOptions options, ILogger<AuthFailureAuditQueue> logger)
    {
        _coalescer = coalescer;
        _logger = logger;
        _channel = Channel.CreateBounded<(AuditEvent, string)>(
            new BoundedChannelOptions(Math.Max(1, options.BufferCapacity)) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = false },
            _ =>
            {
                Interlocked.Increment(ref _dropped);
                AuditMetrics.Dropped.Add(1);
            });
    }

    /// <inheritdoc/>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <inheritdoc/>
    /// <remarks>Steps: TryWrite on a drop-oldest channel always succeeds while the channel is open; after shutdown began the item is simply not queued.</remarks>
    public void Enqueue(AuditEvent auditEvent, string key) => _ = _channel.Writer.TryWrite((auditEvent, key));

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read items until the host stops, handing each to the coalescer (which never throws), and warn once per interval when items were dropped.
    /// 2. On shutdown complete the writer, drain what is queued (at most a few seconds) and flush the coalescer so suppressed counts are written.
    /// </remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        long reported = 0;
        var lastReport = DateTimeOffset.UtcNow;
        try
        {
            await foreach (var (auditEvent, key) in _channel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                await _coalescer.AppendCoalescedAsync(auditEvent, key, stoppingToken).ConfigureAwait(false);
                var now = DateTimeOffset.UtcNow;
                if (now - lastReport >= TimeSpan.FromSeconds(10) && Dropped != reported)
                {
                    var total = Dropped;
                    _logger.LogWarning("{Count} authentication-failure audit events were dropped because the queue was full (total {Total}).", total - reported, total);
                    reported = total;
                    lastReport = now;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Host shutdown: drain below.
        }

        _ = _channel.Writer.TryComplete();
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            while (_channel.Reader.TryRead(out var item))
            {
                await _coalescer.AppendCoalescedAsync(item.Event, item.Key, budget.Token).ConfigureAwait(false);
            }

            await _coalescer.FlushAsync(budget.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("The authentication-failure audit queue could not be fully drained at shutdown.");
        }

        if (Dropped != reported)
        {
            _logger.LogWarning("{Total} authentication-failure audit events were dropped because the queue was full.", Dropped);
        }
    }
}
