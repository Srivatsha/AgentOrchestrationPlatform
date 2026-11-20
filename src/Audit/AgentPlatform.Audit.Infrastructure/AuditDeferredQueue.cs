// File: AuditDeferredQueue.cs
// The bounded background queue in front of the coalescing writers (build-platform-audit, threat note T2). It is the host-neutral form of the Credential
// Broker's AuthFailureAuditQueue (CC-F04): an UNAUTHENTICATED request must never take the audit chain lock on the request thread, because required
// (fail-closed) writes need that same lock, so a flood of bad tokens would otherwise starve legitimate grants. The request only enqueues (a lock-free
// channel write); a background reader hands each item to a coalescing writer, which writes the first row per key and window, counts the rest and
// enforces a global per-window cap.
//
// Two lanes (review finding PA-F05):
//   anonymous      events of callers with no validated identity and no proven tenant (AuditDeferredLanes.IsAnonymous): capacity Audit:BufferCapacity,
//                  the shared IAuditCoalescingWriter and its global cap Audit:CoalesceMaxImmediatePerWindow (flushed by AuditCoalescerFlushService).
//   authenticated  everything else (401/403 of authenticated callers, access.session.first-seen, a proven webhook fire, AUDIT_WRITE_FAILED rows):
//                  capacity Audit:AuthenticatedBufferCapacity and its OWN coalescing writer with the cap Audit:AuthenticatedCoalesceMaxImmediatePerWindow,
//                  flushed by this service. An anonymous flood can neither evict these items nor fold them into its GlobalCapExceeded summary.
//
// Bounded and lossy by design: when a lane is full its OLDEST item is dropped and counted (metric audit.buffer.dropped and a periodic warning). On
// shutdown the readers drain what is queued (bounded wait) and flush both coalescers so suppressed counts reach the table.
// Registered by AddAuditDeferredQueue (the Platform API calls it; the Broker keeps its own queue).

using System.Threading.Channels;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Audit.Infrastructure;

/// <summary>The two bounded drop-oldest lanes and their background readers.</summary>
public sealed class AuditDeferredQueue : BackgroundService, IAuditDeferredQueue
{
    private readonly Lane _anonymous;
    private readonly Lane _authenticated;
    private readonly AuditOptions _options;
    private readonly ILogger<AuditDeferredQueue> _logger;

    /// <summary>Creates the queue.</summary>
    /// <param name="anonymous">The coalescing writer of the anonymous lane (the shared one, with the anonymous global cap).</param>
    /// <param name="authenticated">The coalescing writer of the authenticated lane (its own windows and cap).</param>
    /// <param name="options">The audit options (lane capacities, window length).</param>
    /// <param name="logger">Logs dropped counts (numbers only).</param>
    public AuditDeferredQueue(IAuditCoalescingWriter anonymous, IAuditCoalescingWriter authenticated, AuditOptions options, ILogger<AuditDeferredQueue> logger)
    {
        _options = options;
        _logger = logger;
        _anonymous = new Lane("anonymous", anonymous, options.BufferCapacity);
        _authenticated = new Lane("authenticated", authenticated, options.AuthenticatedBufferCapacity);
    }

    /// <inheritdoc/>
    public long Dropped => _anonymous.Dropped + _authenticated.Dropped;

    /// <summary>Gets how many anonymous-lane items were dropped because the lane was full.</summary>
    public long AnonymousDropped => _anonymous.Dropped;

    /// <summary>Gets how many authenticated-lane items were dropped because the lane was full.</summary>
    public long AuthenticatedDropped => _authenticated.Dropped;

    /// <summary>Gets whether every item enqueued so far was handed to its coalescer or dropped (tests wait on it before an explicit flush).</summary>
    public bool IsIdle => _anonymous.IsIdle && _authenticated.IsIdle;

    /// <inheritdoc/>
    /// <remarks>Steps: choose the lane (AuditDeferredLanes.IsAnonymous); TryWrite on a drop-oldest channel always succeeds while the channel is open; after
    /// shutdown began the item is simply not queued.</remarks>
    public void Enqueue(AuditEvent auditEvent, string key) =>
        (AuditDeferredLanes.IsAnonymous(auditEvent) ? _anonymous : _authenticated).Enqueue(auditEvent, key);

    /// <summary>Flushes the closed windows of BOTH coalescers now (the anonymous one is also flushed by AuditCoalescerFlushService on its timer).</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the summary rows were written.</returns>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        await _anonymous.Coalescer.FlushAsync(cancellationToken).ConfigureAwait(false);
        await _authenticated.Coalescer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Run both lane readers and the authenticated coalescer's flush timer until the host stops; each reader hands items to its coalescer (which never
    ///    throws) and warns once per interval when items were dropped.
    /// 2. On shutdown complete both writers, drain what is queued (at most a few seconds) and flush both coalescers so suppressed counts are written.
    /// </remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.WhenAll(ReadAsync(_anonymous, stoppingToken), ReadAsync(_authenticated, stoppingToken), FlushLoopAsync(stoppingToken)).ConfigureAwait(false);

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await _anonymous.DrainAsync(budget.Token).ConfigureAwait(false);
            await _authenticated.DrainAsync(budget.Token).ConfigureAwait(false);
            await FlushAsync(budget.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("The deferred audit queue could not be fully drained at shutdown.");
        }
    }

    /// <summary>Reads one lane until the host stops.</summary>
    /// <param name="lane">The lane.</param>
    /// <param name="stoppingToken">Host shutdown.</param>
    /// <returns>A task that completes at shutdown.</returns>
    /// <remarks>Steps: hand each item to the lane's coalescer and count it processed; every ten seconds warn when the lane dropped items since the last
    /// warning; host shutdown ends the loop quietly.</remarks>
    private async Task ReadAsync(Lane lane, CancellationToken stoppingToken)
    {
        long reported = 0;
        var lastReport = DateTimeOffset.UtcNow;
        try
        {
            await foreach (var (auditEvent, key) in lane.Channel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await lane.Coalescer.AppendCoalescedAsync(auditEvent, key, stoppingToken).ConfigureAwait(false);
                }
                finally
                {
                    lane.MarkProcessed();
                }

                var now = DateTimeOffset.UtcNow;
                if (now - lastReport >= TimeSpan.FromSeconds(10) && lane.Dropped != reported)
                {
                    var total = lane.Dropped;
                    _logger.LogWarning("{Count} deferred audit events of the {Lane} lane were dropped because the lane was full (total {Total}).", total - reported, lane.Name, total);
                    reported = total;
                    lastReport = now;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Host shutdown: drained by ExecuteAsync.
        }
    }

    /// <summary>Flushes the authenticated coalescer every window length (the anonymous one has AuditCoalescerFlushService).</summary>
    /// <param name="stoppingToken">Host shutdown.</param>
    /// <returns>A task that completes at shutdown.</returns>
    private async Task FlushLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, _options.CoalesceWindowSeconds)));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await _authenticated.Coalescer.FlushAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Host shutdown.
        }
    }

    /// <summary>One bounded drop-oldest lane, its coalescer and its counters.</summary>
    private sealed class Lane
    {
        private long _dropped;
        private long _enqueued;
        private long _processed;

        /// <summary>Creates the lane.</summary>
        /// <param name="name">The lane name (for the log line).</param>
        /// <param name="coalescer">The coalescing writer the reader feeds.</param>
        /// <param name="capacity">The channel capacity (at least 1).</param>
        public Lane(string name, IAuditCoalescingWriter coalescer, int capacity)
        {
            Name = name;
            Coalescer = coalescer;
            Channel = System.Threading.Channels.Channel.CreateBounded<(AuditEvent, string)>(
                new BoundedChannelOptions(Math.Max(1, capacity)) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = false },
                _ =>
                {
                    Interlocked.Increment(ref _dropped);
                    Interlocked.Increment(ref _processed);
                    AuditMetrics.Dropped.Add(1);
                });
        }

        /// <summary>Gets the lane name.</summary>
        public string Name { get; }

        /// <summary>Gets the lane's coalescing writer.</summary>
        public IAuditCoalescingWriter Coalescer { get; }

        /// <summary>Gets the channel.</summary>
        public Channel<(AuditEvent Event, string Key)> Channel { get; }

        /// <summary>Gets the dropped count.</summary>
        public long Dropped => Interlocked.Read(ref _dropped);

        /// <summary>Gets whether every enqueued item was processed or dropped.</summary>
        public bool IsIdle => Interlocked.Read(ref _processed) >= Interlocked.Read(ref _enqueued);

        /// <summary>Queues one item (counted only when the channel accepted it).</summary>
        /// <param name="auditEvent">The event.</param>
        /// <param name="key">The coalescing key.</param>
        public void Enqueue(AuditEvent auditEvent, string key)
        {
            Interlocked.Increment(ref _enqueued);
            if (!Channel.Writer.TryWrite((auditEvent, key)))
            {
                Interlocked.Increment(ref _processed);
            }
        }

        /// <summary>Counts one item handed to the coalescer.</summary>
        public void MarkProcessed() => Interlocked.Increment(ref _processed);

        /// <summary>Completes the writer and hands what is still queued to the coalescer.</summary>
        /// <param name="cancellationToken">The shutdown budget.</param>
        /// <returns>A task.</returns>
        public async Task DrainAsync(CancellationToken cancellationToken)
        {
            _ = Channel.Writer.TryComplete();
            while (Channel.Reader.TryRead(out var item))
            {
                await Coalescer.AppendCoalescedAsync(item.Event, item.Key, cancellationToken).ConfigureAwait(false);
                MarkProcessed();
            }
        }
    }
}

/// <summary>Registers the deferred queue.</summary>
public static class AuditDeferredQueueExtensions
{
    /// <summary>Registers <see cref="IAuditDeferredQueue"/> as a hosted singleton (call after AddPlatformAuditing).</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The anonymous lane uses the shared IAuditCoalescingWriter (its global cap and AuditCoalescerFlushService).
    /// 2. The authenticated lane gets its own AuditCoalescingWriter over the same writer, clock and caller context, with the authenticated cap (PA-F05).
    /// 3. Register the queue as a singleton, as the seam and as a hosted service.
    /// </remarks>
    public static IServiceCollection AddAuditDeferredQueue(this IServiceCollection services)
    {
        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<AuditOptions>();
            var authenticatedOptions = new AuditOptions
            {
                CoalesceWindowSeconds = options.CoalesceWindowSeconds,
                CoalesceMaxImmediatePerWindow = options.AuthenticatedCoalesceMaxImmediatePerWindow,
            };
            var authenticated = new AuditCoalescingWriter(
                sp.GetRequiredService<IAuditWriter>(),
                authenticatedOptions,
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<AuditCoalescingWriter>>(),
                sp.GetRequiredService<IAuditCallerContextAccessor>());
            return new AuditDeferredQueue(sp.GetRequiredService<IAuditCoalescingWriter>(), authenticated, options, sp.GetRequiredService<ILogger<AuditDeferredQueue>>());
        });
        services.AddSingleton<IAuditDeferredQueue>(sp => sp.GetRequiredService<AuditDeferredQueue>());
        services.AddHostedService(sp => sp.GetRequiredService<AuditDeferredQueue>());
        return services;
    }
}
