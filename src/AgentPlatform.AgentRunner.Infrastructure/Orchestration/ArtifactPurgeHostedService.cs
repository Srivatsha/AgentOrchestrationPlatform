// File: ArtifactPurgeHostedService.cs
// The retention purge of the artifact store (build-connector-framework D8, C39, C50). One instance of the Runner fleet runs it at a time, under the SQL
// lease "runner:artifact-purge" (sp_getapplock through the Coordination component, the same pattern as the trigger scheduler). While it holds the lease
// it deletes expired artifacts in batches of 500: the object first (key rebuilt from the row's Guid columns), then the row to Deleted. "Expired" means
// past ExpiresAt, OR past CreatedAt plus the tenant's CURRENT retention, so lowering a tenant's retention applies to artifacts that already exist; stale
// Pending rows (older than one hour) are cleaned up the same way. The service does nothing when no artifact backend is configured on this host.

using AgentPlatform.Artifacts.Application.Services;
using AgentPlatform.Coordination.Application;
using AgentPlatform.Coordination.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>Runs the artifact purge under a lease.</summary>
public sealed class ArtifactPurgeHostedService : BackgroundService
{
    /// <summary>The lease name (one purge across the Runner fleet).</summary>
    public const string LeaseName = "runner:artifact-purge";

    private const int BatchSize = 500;

    private readonly IServiceProvider _services;
    private readonly IDistributedLeaseFactory _leases;
    private readonly LeaseTimingOptions _timing;
    private readonly IConfiguration _configuration;
    private readonly ILoggerFactory _loggers;
    private volatile LeaseGuardedRunner? _runner;

    /// <summary>True while this instance holds the purge lease (a test and a health probe may read it).</summary>
    public bool IsLeader => _runner?.IsLeader ?? false;

    /// <summary>Creates the hosted service.</summary>
    /// <param name="services">Used to find the purge service (absent when no backend is configured).</param>
    /// <param name="leases">Creates lease handles.</param>
    /// <param name="timing">Lease retry and verification intervals.</param>
    /// <param name="configuration">Host configuration (BackgroundServices:Enabled, Artifacts:PurgeIntervalSeconds).</param>
    /// <param name="loggers">Logger factory.</param>
    public ArtifactPurgeHostedService(IServiceProvider services, IDistributedLeaseFactory leases, LeaseTimingOptions timing, IConfiguration configuration, ILoggerFactory loggers)
    {
        _services = services;
        _leases = leases;
        _timing = timing;
        _configuration = configuration;
        _loggers = loggers;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Do nothing when background services are off or no artifact backend is configured on this host.
    /// 2. Contend for the lease; while it is held, purge batches until a batch is not full, then wait the interval (default 300 s) and repeat.
    /// </remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var purge = _services.GetService<ArtifactPurgeService>();
        if (!_configuration.AreBackgroundServicesEnabled() || !_configuration.GetValue("Artifacts:PurgeEnabled", true) || purge is null)
        {
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Max(1, _configuration.GetValue("Artifacts:PurgeIntervalSeconds", 300)));
        var runner = new LeaseGuardedRunner(_leases, LeaseName, _timing, _loggers.CreateLogger<ArtifactPurgeHostedService>());
        _runner = runner;
        await runner.RunAsync(async ct =>
        {
            while (!ct.IsCancellationRequested)
            {
                while (await purge.PurgeOnceAsync(BatchSize, ct).ConfigureAwait(false) >= BatchSize)
                {
                }

                await Task.Delay(interval, ct).ConfigureAwait(false);
            }
        }, stoppingToken).ConfigureAwait(false);
    }
}
