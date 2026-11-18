// File: SlaMonitorHostedService.cs
// The hosted service that calls ISlaMonitor.RunSweepAsync on a fixed interval, per this component's Deliverables ("SLA
// monitor sweep writing SlaEscalations on breach"). Since the consolidation it runs INSIDE the Platform API (it used to be
// the Approvals Worker, which the dev scripts never started, so escalations never ran in dev). Several API instances may each
// host one; a SQL lease (see AgentPlatform.Coordination) guarantees only ONE sweeps at a time, so a breach is escalated by a
// single instance. Mirrors TriggerSchedulerHostedService: thin BackgroundService, one DI scope per sweep, all sweep logic in
// Application/Services/SlaMonitorSweepService.cs.

using System.Diagnostics;
using AgentPlatform.Observability.Application.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.Coordination.Application;

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Background;

/// <summary>Runs an <see cref="ISlaMonitor"/> sweep on a fixed interval, only while this instance holds the SLA lease.</summary>
public sealed class SlaMonitorHostedService : BackgroundService
{
    /// <summary>The lease name every Platform API instance contends for to be the one SLA escalator.</summary>
    public const string LeaseName = "platformapi:sla-escalations";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SlaMonitorHostedService> _logger;
    private readonly LeaseGuardedRunner _runner;
    private readonly TimeSpan _sweepInterval;
    private long _sweeps;

    /// <summary>Creates the hosted service.</summary>
    /// <param name="scopeFactory">Used to create one DI scope per sweep.</param>
    /// <param name="logger">Logger for sweep-level diagnostics.</param>
    /// <param name="leaseFactory">Creates the lease handles the runner contends with.</param>
    /// <param name="leaseTiming">Lease retry and verification intervals.</param>
    /// <param name="sweepInterval">How often to run a sweep; defaults to 60 seconds.</param>
    public SlaMonitorHostedService(
        IServiceScopeFactory scopeFactory,
        ILogger<SlaMonitorHostedService> logger,
        IDistributedLeaseFactory leaseFactory,
        LeaseTimingOptions leaseTiming,
        TimeSpan? sweepInterval = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _sweepInterval = sweepInterval ?? TimeSpan.FromSeconds(60);
        _runner = new LeaseGuardedRunner(leaseFactory, LeaseName, leaseTiming, logger);
    }

    /// <summary>Gets whether this instance currently holds the SLA lease (and so is the one sweeping).</summary>
    public bool IsLeader => _runner.IsLeader;

    /// <summary>Gets how many sweeps this instance has started, successful or not.</summary>
    public long SweepsRun => Interlocked.Read(ref _sweeps);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Hand the sweep loop to the lease runner, which runs it only while this instance holds the lease.
    /// 2. The loop ticks on a PeriodicTimer, creates a DI scope per tick, resolves ISlaMonitor and calls RunSweepAsync.
    /// 3. Logs (never lets escape) an unexpected exception from a sweep - the next sweep re-evaluates every breached task.
    /// 4. The lease runner cancels the loop's token when the lease is lost.
    /// </remarks>
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        _runner.RunAsync(SweepLoopAsync, stoppingToken);

    /// <summary>The guarded work: sweep until the token is cancelled (by shutdown or by losing the lease).</summary>
    /// <param name="cancellationToken">Cancelled on shutdown or lease loss.</param>
    private async Task SweepLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_sweepInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    Interlocked.Increment(ref _sweeps);
                    using var scope = _scopeFactory.CreateScope();
                    var monitor = scope.ServiceProvider.GetRequiredService<ISlaMonitor>();

                    // Telemetry: each sweep is its own root trace (background work has no caller). An empty sweep is
                    // made unrecorded below so it is never exported; only sweeps that escalated something are kept.
                    using var sweep = TraceContextCarrier.StartRoot(PlatformTelemetry.Source, TelemetryNames.SlaEscalationActivity, ActivityKind.Internal, links: null);
                    int escalatedCount;
                    try
                    {
                        escalatedCount = await monitor.RunSweepAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception) when (sweep is not null)
                    {
                        sweep.SetStatus(ActivityStatusCode.Error, "sla sweep failed");
                        throw;
                    }

                    sweep?.SetTag("escalated.count", escalatedCount);
                    if (sweep is not null && escalatedCount == 0)
                    {
                        sweep.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
                    }

                    if (escalatedCount > 0)
                    {
                        _logger.LogInformation("SLA monitor sweep escalated {Count} breached approval task(s).", escalatedCount);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SLA monitor sweep failed unexpectedly; will retry on the next tick.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown or lease loss.
        }
    }
}
