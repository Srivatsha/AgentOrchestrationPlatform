// File: HostedServices.cs
// The background parts of the audit component:
//   AuditBackgroundSink       IAuditBackgroundSink and its pump: a bounded in-memory buffer (drop-oldest, counted) drained by one background loop that
//                             writes through IAuditWriter. A write that fails because the database is not reachable yet is RETRIED (the event stays in hand),
//                             so events produced during start-up, before the secrets provider has supplied the connection string, are flushed after the first
//                             successful connection instead of being lost. A refused event (catalog or guard) is dropped and counted: retrying cannot fix it.
//   AuditCoalescerFlushService  closes coalescing windows every window length and writes the summary rows.
//   AuditPurgeHostedService   runs IAuditPurgeJob on an interval; registered only when Audit:PurgeEnabled is true.

using System.Threading.Channels;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Audit.Infrastructure;

/// <summary>The bounded buffer and its pump.</summary>
public sealed class AuditBackgroundSink : BackgroundService, IAuditBackgroundSink
{
    private readonly Channel<AuditEvent> _channel;
    private readonly IAuditWriter _writer;
    private readonly IAuditCallerContextAccessor _context;
    private readonly AuditOptions _options;
    private readonly ILogger<AuditBackgroundSink> _logger;
    private long _dropped;

    /// <summary>Creates the sink.</summary>
    /// <param name="writer">The writer the pump drains into.</param>
    /// <param name="context">The ambient context, captured when an event is queued.</param>
    /// <param name="options">The capacity and retry delay.</param>
    /// <param name="logger">Logs drops and retries (counts and exception type names only).</param>
    public AuditBackgroundSink(IAuditWriter writer, IAuditCallerContextAccessor context, AuditOptions options, ILogger<AuditBackgroundSink> logger)
    {
        _writer = writer;
        _context = context;
        _options = options;
        _logger = logger;
        _channel = Channel.CreateBounded<AuditEvent>(
            new BoundedChannelOptions(options.BufferCapacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = false },
            _ =>
            {
                Interlocked.Increment(ref _dropped);
                AuditMetrics.Dropped.Add(1);
            });
    }

    /// <summary>Gets how many queued events were dropped because the buffer was full.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <inheritdoc/>
    /// <remarks>Steps: capture the ambient caller context now (the pump runs on another flow), then try to queue; never blocks or throws.</remarks>
    public void Enqueue(AuditEvent auditEvent)
    {
        try
        {
            var captured = auditEvent.Caller is null ? auditEvent with { Caller = _context.Current, OccurredAt = auditEvent.OccurredAt ?? DateTimeOffset.UtcNow } : auditEvent;
            _channel.Writer.TryWrite(captured);
        }
        catch (Exception ex)
        {
            _logger.LogError("An audit event could not be queued ({FailureType}).", ex.GetType().Name);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Take the next event.
    /// 2. Write it. A store failure or lock timeout waits the retry delay and tries the same event again (the database may not be up yet).
    /// 3. A refused event is dropped with an error log (event type only).
    /// </remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var item in _channel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        await _writer.AppendAsync(item, stoppingToken).ConfigureAwait(false);
                        break;
                    }
                    catch (AuditWriteException ex) when (ex.Reason == AuditWriteFailure.Refused)
                    {
                        _logger.LogError("A buffered audit event of type {EventType} was refused and dropped: {Reason}", item.EventType, ex.Message);
                        break;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogWarning("The audit store is not available for a buffered event ({FailureType}); retrying.", ex.GetType().Name);
                        await Task.Delay(_options.BufferRetryDelayMs, stoppingToken).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Host shutdown.
        }
    }
}

/// <summary>Writes the summary rows of closed coalescing windows.</summary>
public sealed class AuditCoalescerFlushService : BackgroundService
{
    private readonly IAuditCoalescingWriter _coalescer;
    private readonly AuditOptions _options;

    /// <summary>Creates the service.</summary>
    /// <param name="coalescer">The coalescing writer.</param>
    /// <param name="options">The window length.</param>
    public AuditCoalescerFlushService(IAuditCoalescingWriter coalescer, AuditOptions options)
    {
        _coalescer = coalescer;
        _options = options;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: every window length, flush closed windows; a failure is already logged by the coalescer and never stops the loop.</remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.CoalesceWindowSeconds));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await _coalescer.FlushAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Host shutdown.
        }
    }
}

/// <summary>Runs the governed purge on an interval.</summary>
public sealed class AuditPurgeHostedService : BackgroundService
{
    private readonly IAuditPurgeJob _job;
    private readonly AuditOptions _options;
    private readonly ILogger<AuditPurgeHostedService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="job">The purge job.</param>
    /// <param name="options">The interval.</param>
    /// <param name="logger">Logs the outcome (counts only).</param>
    public AuditPurgeHostedService(IAuditPurgeJob job, AuditOptions options, ILogger<AuditPurgeHostedService> logger)
    {
        _job = job;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: run once per interval; log the count; a failure is logged and the next tick tries again.</remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(_options.PurgeIntervalMinutes));
        try
        {
            do
            {
                try
                {
                    var result = await _job.RunAsync(stoppingToken).ConfigureAwait(false);
                    if (result.RowsPurged > 0)
                    {
                        _logger.LogInformation("The audit purge removed {Count} row(s) older than the retention.", result.RowsPurged);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError("The audit purge failed ({FailureType}); it will run again at the next interval.", ex.GetType().Name);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // Host shutdown.
        }
    }
}
