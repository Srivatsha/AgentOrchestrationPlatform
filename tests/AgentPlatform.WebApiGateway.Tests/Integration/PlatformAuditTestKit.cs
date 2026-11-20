// File: PlatformAuditTestKit.cs
// Shared helpers of the build-platform-audit tests (review cycle 1):
//   ManualAuditClock       a settable TimeProvider for the coalescing writers only (QA-09: coalescing is proven with a long window and an explicit flush,
//                          never by waiting for a short real window).
//   AuditTestHost          rewires a test host's audit options and coalescers (manual clock, window, caps, export cap) after Program registered them.
//   AuditQueueProbe        waits until the deferred queue handed every item to its coalescer, then advances the clock and flushes both lanes.
//   RecordingAuditStore    wraps the real store and records, per append, the event type, principal type and whether it ran on a request thread
//                          (PA-F01: no anonymous append may run inline).
//   CapturingLoggerProvider collects log entries (category, level, message) so a test can prove the audit middleware logged no Error (PA-F06).
// Nothing here weakens the host: the real store, writer, catalog and middleware stay in place.

using System.Collections.Concurrent;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.Audit.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>A settable clock for the audit coalescers.</summary>
public sealed class ManualAuditClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;

    /// <inheritdoc/>
    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>Moves the clock forward.</summary>
    /// <param name="by">How far.</param>
    public void Advance(TimeSpan by) => _now = _now.Add(by);
}

/// <summary>Rewires a test host's audit coalescing after Program registered it.</summary>
public static class AuditTestHost
{
    /// <summary>The long coalescing window the tests use (an hour: nothing closes on its own during a test).</summary>
    public const int LongWindowSeconds = 3600;

    /// <summary>Gives the host a manual coalescing clock, a long window and optional tuning of the other audit options.</summary>
    /// <param name="services">The host's services (inside ConfigureTestServices).</param>
    /// <param name="clock">The clock the two coalescers read.</param>
    /// <param name="tune">Optional changes to the options (caps, capacities, export cap).</param>
    /// <remarks>
    /// Steps:
    /// 1. Change the registered AuditOptions instance (Program bound it eagerly from configuration, so configuration overrides would come too late).
    /// 2. Replace the shared coalescer and the deferred queue with instances built over the manual clock (same writer, options and caller context).
    /// </remarks>
    public static void Use(IServiceCollection services, ManualAuditClock clock, Action<AuditOptions>? tune = null)
    {
        var options = (AuditOptions)services.Last(d => d.ServiceType == typeof(AuditOptions)).ImplementationInstance!;
        options.CoalesceWindowSeconds = LongWindowSeconds;
        tune?.Invoke(options);

        services.RemoveAll<IAuditCoalescingWriter>();
        services.AddSingleton<IAuditCoalescingWriter>(sp => new AuditCoalescingWriter(
            sp.GetRequiredService<IAuditWriter>(), options, clock, sp.GetRequiredService<ILogger<AuditCoalescingWriter>>(), sp.GetRequiredService<IAuditCallerContextAccessor>()));
        services.RemoveAll<AuditDeferredQueue>();
        services.AddSingleton(sp =>
        {
            var authenticated = new AuditCoalescingWriter(
                sp.GetRequiredService<IAuditWriter>(),
                new AuditOptions { CoalesceWindowSeconds = options.CoalesceWindowSeconds, CoalesceMaxImmediatePerWindow = options.AuthenticatedCoalesceMaxImmediatePerWindow },
                clock,
                sp.GetRequiredService<ILogger<AuditCoalescingWriter>>(),
                sp.GetRequiredService<IAuditCallerContextAccessor>());
            return new AuditDeferredQueue(sp.GetRequiredService<IAuditCoalescingWriter>(), authenticated, options, sp.GetRequiredService<ILogger<AuditDeferredQueue>>());
        });
    }

    /// <summary>Changes only the registered audit options (no clock change).</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="tune">The change.</param>
    public static void Tune(IServiceCollection services, Action<AuditOptions> tune) =>
        tune((AuditOptions)services.Last(d => d.ServiceType == typeof(AuditOptions)).ImplementationInstance!);
}

/// <summary>Drives the deferred queue in tests.</summary>
public static class AuditQueueProbe
{
    /// <summary>Waits (bounded) until every queued item was handed to its coalescer.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="seconds">The bound.</param>
    /// <returns>A task.</returns>
    public static async Task WaitIdleAsync(IServiceProvider services, int seconds = 60)
    {
        var queue = services.GetRequiredService<AuditDeferredQueue>();
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!queue.IsIdle && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        Assert.True(queue.IsIdle, "The deferred audit queue did not drain in time.");
    }

    /// <summary>Waits until idle, closes every window by advancing the manual clock past it, and flushes both lanes (summary rows are written now).</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="clock">The manual clock.</param>
    /// <returns>A task.</returns>
    public static async Task CloseWindowsAsync(IServiceProvider services, ManualAuditClock clock)
    {
        await WaitIdleAsync(services);
        clock.Advance(TimeSpan.FromSeconds(AuditTestHost.LongWindowSeconds + 1));
        await services.GetRequiredService<AuditDeferredQueue>().FlushAsync();
    }
}

/// <summary>One append seen by <see cref="RecordingAuditStore"/>.</summary>
/// <param name="EventType">The event type.</param>
/// <param name="PrincipalType">The caller's principal type.</param>
/// <param name="UserAgent">The caller's user agent (the tests' marker).</param>
/// <param name="OnRequestThread">Whether the append ran inside an HTTP request's execution context.</param>
public sealed record RecordedAppend(string EventType, string PrincipalType, string? UserAgent, bool OnRequestThread);

/// <summary>Wraps the real store and records every append (PA-F01 store spy).</summary>
public sealed class RecordingAuditStore : IAuditStore
{
    private readonly IAuditStore _inner;
    private readonly IHttpContextAccessor _http;

    /// <summary>Creates the spy.</summary>
    /// <param name="inner">The real store.</param>
    /// <param name="http">The request accessor (non-null HttpContext means the append runs on a request's execution context).</param>
    public RecordingAuditStore(IAuditStore inner, IHttpContextAccessor http)
    {
        _inner = inner;
        _http = http;
    }

    /// <summary>Gets every append so far.</summary>
    public ConcurrentQueue<RecordedAppend> Appends { get; } = new();

    /// <inheritdoc/>
    public Task<AuditRecord> AppendAsync(AuditRecordDraft draft, CancellationToken cancellationToken)
    {
        Appends.Enqueue(new RecordedAppend(draft.Template.EventType, draft.Template.PrincipalType, draft.Template.UserAgent, _http.HttpContext is not null));
        return _inner.AppendAsync(draft, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken cancellationToken) => _inner.QueryAsync(query, cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<AuditRecord> ReadChainAsync(int chainId, long? fromSequence, long? toSequence, CancellationToken cancellationToken) => _inner.ReadChainAsync(chainId, fromSequence, toSequence, cancellationToken);

    /// <inheritdoc/>
    public Task<AuditAnchor?> GetAnchorAsync(int chainId, CancellationToken cancellationToken) => _inner.GetAnchorAsync(chainId, cancellationToken);

    /// <inheritdoc/>
    public Task<(AuditPurgeResult Result, AuditRecord? PurgeEvent)> PurgeAsync(DateTime cutoffUtc, Func<AuditPurgeResult, AuditRecordDraft> buildEvent, CancellationToken cancellationToken) => _inner.PurgeAsync(cutoffUtc, buildEvent, cancellationToken);
}

/// <summary>One captured log entry.</summary>
/// <param name="Category">The logger category.</param>
/// <param name="Level">The level.</param>
/// <param name="Message">The formatted message.</param>
public sealed record CapturedLog(string Category, LogLevel Level, string Message);

/// <summary>Collects log entries of a test host.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    /// <summary>Gets every entry so far.</summary>
    public ConcurrentQueue<CapturedLog> Entries { get; } = new();

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, Entries);

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    private sealed class Logger : ILogger
    {
        private readonly string _category;
        private readonly ConcurrentQueue<CapturedLog> _entries;

        public Logger(string category, ConcurrentQueue<CapturedLog> entries)
        {
            _category = category;
            _entries = entries;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _entries.Enqueue(new CapturedLog(_category, logLevel, formatter(state, exception)));
    }
}
