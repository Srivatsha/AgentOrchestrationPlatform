// File: AuditDeferredQueue.cs
// The bounded background queue in front of the coalescing writer (build-platform-audit, threat note T2). It is the host-neutral form of the Credential
// Broker's AuthFailureAuditQueue (CC-F04): an UNAUTHENTICATED request must never take the audit chain lock on the request thread, because required
// (fail-closed) writes need that same lock, so a flood of bad tokens would otherwise starve legitimate grants. The request only enqueues (a lock-free
// channel write); one background reader hands each item to IAuditCoalescingWriter, which writes the first row per key and window, counts the rest and
// enforces the global per-window cap.
//
// Bounded and lossy by design: when the queue is full the OLDEST item is dropped and counted (metric audit.buffer.dropped and a periodic warning). On
// shutdown the reader drains what is queued (bounded wait) and flushes the coalescer so suppressed counts reach the table.
// Registered by AddAuditDeferredQueue (the Platform API calls it; the Broker keeps its own queue).

using System.Threading.Channels;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Audit.Infrastructure;

/// <summary>The bounded drop-oldest channel and its single background reader.</summary>
public sealed class AuditDeferredQueue : BackgroundService, IAuditDeferredQueue
{
    private readonly Channel<(AuditEvent Event, string Key)> _channel;
    private readonly IAuditCoalescingWriter _coalescer;
    private readonly ILogger<AuditDeferredQueue> _logger;
    private long _dropped;

    /// <summary>Creates the queue.</summary>
    /// <param name="coalescer">The coalescing writer the reader feeds.</param>
    /// <param name="options">The audit options (the buffer capacity).</param>
    /// <param name="logger">Logs dropped counts (numbers only).</param>
    public AuditDeferredQueue(IAuditCoalescingWriter coalescer, AuditOptions options, ILogger<AuditDeferredQueue> logger)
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
                    _logger.LogWarning("{Count} deferred audit events were dropped because the queue was full (total {Total}).", total - reported, total);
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
            _logger.LogWarning("The deferred audit queue could not be fully drained at shutdown.");
        }
    }
}

/// <summary>Registers the deferred queue.</summary>
public static class AuditDeferredQueueExtensions
{
    /// <summary>Registers <see cref="IAuditDeferredQueue"/> as a hosted singleton (call after AddPlatformAuditing).</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddAuditDeferredQueue(this IServiceCollection services)
    {
        services.AddSingleton<AuditDeferredQueue>();
        services.AddSingleton<IAuditDeferredQueue>(sp => sp.GetRequiredService<AuditDeferredQueue>());
        services.AddHostedService(sp => sp.GetRequiredService<AuditDeferredQueue>());
        return services;
    }
}
