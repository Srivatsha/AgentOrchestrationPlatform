// File: TriggerSchedulerHostedService.cs
// The Worker's own hosted service - the process that actually calls
// ITriggerScheduler.RunPollingCycleAsync on a fixed interval, per this chunk's Deliverables ("The
// scheduler loop itself, polymorphic over registered ITrigger instances"). Kept as a thin
// BackgroundService: all real orchestration logic lives in Application/Services/
// TriggerSchedulerService.cs, so this class's only job is the timing loop and creating one scoped
// service provider per cycle (ITriggerScheduler and its EF Core dependencies are scoped, not
// singleton, since WorkflowRegistryDbContext is scoped).

using Microsoft.Extensions.DependencyInjection;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;

namespace AgentPlatform.WorkflowRegistry.Worker;

/// <summary>Polls every registered <see cref="Application.Interfaces.ITrigger"/> on a fixed interval.</summary>
public sealed class TriggerSchedulerHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<TriggerSchedulerHostedService> _logger;
    private readonly TimeSpan _pollInterval;

    /// <summary>Creates the hosted service.</summary>
    /// <param name="scopeFactory">Used to create one DI scope per polling cycle.</param>
    /// <param name="logger">Logger for cycle-level diagnostics.</param>
    /// <param name="pollInterval">How often to run a polling cycle; defaults to 15 seconds. This is
    /// deliberately HALF of TriggerSchedulerService's 30-second look-back window: with interval ==
    /// window, any tick that runs even slightly late leaves a gap no window covers, and a cron
    /// occurrence landing in it never fires. Overlapping windows are safe - the occurrence's exact
    /// instant is the fire-ledger key, so it still fires once.</param>
    public TriggerSchedulerHostedService(IServiceScopeFactory scopeFactory, ILogger<TriggerSchedulerHostedService> logger, TimeSpan? pollInterval = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(15);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. On a fixed interval (via PeriodicTimer, which does not drift under a slow cycle the way
    ///    a plain Task.Delay loop measured from cycle-start would), create a new DI scope.
    /// 2. Resolve ITriggerScheduler from that scope and call RunPollingCycleAsync.
    /// 3. Log (but never let escape) an unexpected exception from the cycle itself - a single bad
    ///    cycle must not crash the whole Worker process, since the next cycle re-evaluates every
    ///    trigger from a clean slate regardless of what the prior cycle did.
    /// </remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_pollInterval);

        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var scheduler = scope.ServiceProvider.GetRequiredService<ITriggerScheduler>();
                await scheduler.RunPollingCycleAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Normal shutdown path - the host is stopping.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Trigger scheduler polling cycle failed unexpectedly; will retry on the next tick.");
            }
        }
    }
}
