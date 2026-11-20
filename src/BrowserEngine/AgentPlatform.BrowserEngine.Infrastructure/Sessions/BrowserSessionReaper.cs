// File: BrowserSessionReaper.cs
// The hosted service that keeps the session table honest (BE-C42): at start it deletes every leftover profile folder under the work root (a crash or a kill can leave
// them), then a reaper closes sessions that outlived their idle time or maximum lifetime, and at Runner shutdown it closes every session. It only runs when the engine is
// registered. Failures are logged by type only and never stop the loop.

using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Infrastructure.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.BrowserEngine.Infrastructure.Sessions;

/// <summary>Purges at start, reaps expired sessions, closes everything at shutdown.</summary>
public sealed class BrowserSessionReaper : BackgroundService
{
    private readonly BrowserSessionService _sessions;
    private readonly BrowserEngineRegistration _registration;
    private readonly BrowserEngineOptions _options;
    private readonly ILogger<BrowserSessionReaper> _logger;

    /// <summary>Creates the reaper.</summary>
    /// <param name="sessions">The session service.</param>
    /// <param name="registration">Whether the engine is registered.</param>
    /// <param name="options">The operator options.</param>
    /// <param name="logger">Logger.</param>
    public BrowserSessionReaper(BrowserSessionService sessions, BrowserEngineRegistration registration, BrowserEngineOptions options, ILogger<BrowserSessionReaper> logger)
    {
        _sessions = sessions;
        _registration = registration;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. When the engine is registered, delete every leftover profile folder (only names matching the engine's own profile pattern) before any session exists; a work root that is a filesystem root throws here, so the Runner refuses to start.
    /// 2. Then start the reaping loop.
    /// </remarks>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (_registration.IsRegistered)
        {
            var purged = _sessions.PurgeWorkRoot();
            if (purged > 0)
            {
                _logger.LogInformation("Purged {Count} leftover browser profile folder(s) at start.", purged);
            }
        }

        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_registration.IsRegistered)
        {
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.ReaperIntervalSeconds));
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await _sessions.ReapExpiredAsync(DateTime.UtcNow).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning("Reaping expired browser sessions raised {FailureType}.", ex.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    /// <inheritdoc/>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        await _sessions.CloseAllAsync().ConfigureAwait(false);
    }
}
