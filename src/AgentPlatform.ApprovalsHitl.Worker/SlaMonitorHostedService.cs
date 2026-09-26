// File: SlaMonitorHostedService.cs
// The Worker's own hosted service - the process that actually calls ISlaMonitor.RunSweepAsync on
// a fixed interval, per this chunk's Deliverables ("SLA monitor sweep writing SlaEscalations on
// breach"). Mirrors build-workflow-registry's TriggerSchedulerHostedService precedent exactly:
// a thin BackgroundService, one DI scope per sweep (ISlaMonitor and its EF Core dependencies are
// scoped, since ApprovalsHitlDbContext is scoped), all real sweep logic living in
// Application/Services/SlaMonitorSweepService.cs.

namespace AgentPlatform.ApprovalsHitl.Worker;

using Microsoft.Extensions.DependencyInjection;
using AgentPlatform.ApprovalsHitl.Application.Interfaces;

/// <summary>Runs an <see cref="ISlaMonitor"/> sweep on a fixed interval.</summary>
public sealed class SlaMonitorHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SlaMonitorHostedService> _logger;
    private readonly TimeSpan _sweepInterval;

    /// <summary>Creates the hosted service.</summary>
    /// <param name="scopeFactory">Used to create one DI scope per sweep.</param>
    /// <param name="logger">Logger for sweep-level diagnostics.</param>
    /// <param name="sweepInterval">How often to run a sweep; defaults to 60 seconds.</param>
    public SlaMonitorHostedService(IServiceScopeFactory scopeFactory, ILogger<SlaMonitorHostedService> logger, TimeSpan? sweepInterval = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _sweepInterval = sweepInterval ?? TimeSpan.FromSeconds(60);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. On a fixed interval (via PeriodicTimer, which does not drift under a slow sweep the way
    ///    a plain Task.Delay loop measured from sweep-start would), create a new DI scope.
    /// 2. Resolve ISlaMonitor from that scope and call RunSweepAsync.
    /// 3. Log (but never let escape) an unexpected exception from the sweep itself - a single bad
    ///    sweep must not crash the whole Worker process, since the next sweep re-evaluates every
    ///    breached task from a clean slate regardless of what the prior sweep did.
    /// </remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_sweepInterval);

        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var monitor = scope.ServiceProvider.GetRequiredService<ISlaMonitor>();
                var escalatedCount = await monitor.RunSweepAsync(stoppingToken).ConfigureAwait(false);
                if (escalatedCount > 0)
                {
                    _logger.LogInformation("SLA monitor sweep escalated {Count} breached approval task(s).", escalatedCount);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Normal shutdown path - the host is stopping.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SLA monitor sweep failed unexpectedly; will retry on the next tick.");
            }
        }
    }
}
