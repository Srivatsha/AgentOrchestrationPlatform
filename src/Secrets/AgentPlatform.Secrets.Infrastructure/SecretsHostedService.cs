// File: SecretsHostedService.cs
// Host start-up and refresh for the secrets seam. StartAsync reads every secret a component registered as a requirement (SecretRequirement)
// BEFORE the rest of the host starts, so a missing, unreadable or invalid secret stops the host (fail fast). It then re-reads the cached
// secrets every Secrets:RefreshInterval, which is how a rotated key version is noticed without a restart. Nothing is logged but counts.

using AgentPlatform.Secrets.Application;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Secrets.Infrastructure;

/// <summary>Warms the secret cache at start and refreshes it on a schedule.</summary>
public sealed class SecretsHostedService : BackgroundService
{
    private readonly IPlatformSecretProvider _provider;
    private readonly IEnumerable<SecretRequirement> _requirements;
    private readonly SecretsOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<SecretsHostedService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="provider">The provider.</param>
    /// <param name="requirements">The secrets components need at start.</param>
    /// <param name="options">The settings.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">The logger.</param>
    public SecretsHostedService(IPlatformSecretProvider provider, IEnumerable<SecretRequirement> requirements, SecretsOptions options, TimeProvider time, ILogger<SecretsHostedService> logger)
    {
        _provider = provider;
        _requirements = requirements;
        _options = options;
        _time = time;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read every required secret now; any failure throws and the host does not start.
    /// 2. Start the refresh loop.
    /// </remarks>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        var names = _requirements.Select(r => r.Name).Distinct().ToList();
        await _provider.WarmUpAsync(names, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Secrets provider ready: {RequiredCount} required secret(s) read.", names.Count);
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: every refresh interval, ask the provider to refresh; it keeps the last good value on failure.</remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.RefreshInterval, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await _provider.RefreshAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
