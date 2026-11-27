// File: PresenceCheckHostedService.cs
// The Broker's background worker for "is this login in the vault?" checks (build-project-connections R3-B3), beside the lease reaper. Every CredentialBrokerPolicy:PresencePollInterval (a short poll,
// 3 seconds by default) it runs CredentialPresenceService.RunOnceAsync once in its own DI scope (the store's EF context is scoped): close stale Pending rows, claim a bounded batch atomically, re-validate
// each row, ask the backend for the entry's existence only and write Present, Absent or Unknown. A pass failure is logged (exception type only) and the loop carries on; the loop ends only at host
// shutdown. An interval of zero or less disables the worker. The first pass runs at start. The Platform API never touches a credentials/* entry: this worker is the only code that asks the vault.

namespace AgentPlatform.CredentialBroker.Infrastructure.Reaper;

using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Application.Services;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

/// <summary>Runs the vault presence-check worker on a short poll.</summary>
public sealed class PresenceCheckHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly CredentialBrokerPolicyOptions _options;
    private readonly ILogger<PresenceCheckHostedService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="scopes">Creates the per-pass DI scope.</param>
    /// <param name="options">The poll interval and batch size.</param>
    /// <param name="logger">Logs pass failures (exception type only).</param>
    public PresenceCheckHostedService(IServiceScopeFactory scopes, CredentialBrokerPolicyOptions options, ILogger<PresenceCheckHostedService> logger)
    {
        _scopes = scopes;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Do nothing when the interval is zero or less.
    /// 2. Run a pass at start, then one per interval until the host stops.
    /// 3. Each pass resolves CredentialPresenceService in a fresh scope; any exception is logged by type and the loop continues.
    /// </remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.PresencePollInterval <= TimeSpan.Zero)
        {
            return;
        }

        using var timer = new PeriodicTimer(_options.PresencePollInterval);
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError("A vault presence-check pass failed ({FailureType}); the next pass will retry.", ex.GetType().Name);
            }
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    /// <summary>Runs one pass in its own scope.</summary>
    /// <param name="cancellationToken">Host shutdown.</param>
    /// <returns>How many claimed rows the pass closed.</returns>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<CredentialPresenceService>();
        return await service.RunOnceAsync(_options.PresenceBatchSize, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
