// File: LeaseReaperHostedService.cs
// The Broker's background sweep (build-connector-credentials): every CredentialBrokerPolicy:ReaperInterval it runs ILeaseReaper once, in its own DI scope
// (the reaper's EF context is scoped), so leases that were never revoked are revoked after their expiry. The first sweep runs at start, which
// closes whatever a crashed Broker or Runner left outstanding. A sweep failure is logged (exception type only) and the loop carries on; the
// loop ends only at host shutdown. An interval of zero or less disables the loop (the reaper can then be run by another host).

namespace AgentPlatform.CredentialBroker.Infrastructure.Reaper;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Options;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

/// <summary>Runs the lease reaper on a timer.</summary>
public sealed class LeaseReaperHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly CredentialBrokerPolicyOptions _options;
    private readonly ILogger<LeaseReaperHostedService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="scopes">Creates the per-sweep DI scope.</param>
    /// <param name="options">The sweep interval and batch size.</param>
    /// <param name="logger">Logs sweep failures.</param>
    public LeaseReaperHostedService(IServiceScopeFactory scopes, CredentialBrokerPolicyOptions options, ILogger<LeaseReaperHostedService> logger)
    {
        _scopes = scopes;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Do nothing when the interval is zero or less.
    /// 2. Sweep once at start, then once per interval until the host stops.
    /// 3. Each sweep resolves ILeaseReaper in a fresh scope; any exception is logged and the loop continues.
    /// </remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.ReaperInterval <= TimeSpan.Zero)
        {
            return;
        }

        using var timer = new PeriodicTimer(_options.ReaperInterval);
        do
        {
            try
            {
                await SweepOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "A lease reaper sweep failed ({FailureType}); the next sweep will retry.", ex.GetType().Name);
            }
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    /// <summary>Runs one sweep in its own scope.</summary>
    /// <param name="cancellationToken">Host shutdown.</param>
    /// <returns>How many leases the sweep closed.</returns>
    public async Task<int> SweepOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var reaper = scope.ServiceProvider.GetRequiredService<ILeaseReaper>();
        return await reaper.ReapExpiredAsync(_options.ReaperBatchSize, cancellationToken).ConfigureAwait(false);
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
