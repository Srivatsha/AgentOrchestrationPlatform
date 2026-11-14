// File: TriggerSchedulerHostedService.cs
// The hosted service that actually calls ITriggerScheduler.RunPollingCycleAsync on a fixed interval, per this component's
// Deliverables ("The scheduler loop itself, polymorphic over registered ITrigger instances"). Since the consolidation it
// runs INSIDE the Platform API (it used to be the Registry Worker process), so several API instances may each host one; a
// SQL lease (see AgentPlatform.Coordination) guarantees that only ONE of them polls at a time. A non-leader does nothing
// but retry the lease; the leader polls, and stops promptly if it loses the lease. A crashed leader's lease frees itself
// (the database session ends), so another instance takes over within the lease retry interval.
//
// Kept thin: all real orchestration logic lives in Application/Services/TriggerSchedulerService.cs, so this class's job is
// the timing loop and one scoped service provider per cycle (ITriggerScheduler and its EF Core dependencies are scoped).

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using AgentPlatform.Coordination.Application;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Background;

/// <summary>Polls every registered <see cref="ITrigger"/> on a fixed interval, only while this instance holds the scheduler lease.</summary>
public sealed class TriggerSchedulerHostedService : BackgroundService
{
    /// <summary>The lease name every Platform API instance contends for to be the one trigger scheduler.</summary>
    public const string LeaseName = "platformapi:trigger-scheduler";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<TriggerSchedulerHostedService> _logger;
    private readonly LeaseGuardedRunner _runner;
    private readonly TimeSpan _pollInterval;
    private long _cycles;

    /// <summary>Creates the hosted service.</summary>
    /// <param name="scopeFactory">Used to create one DI scope per polling cycle.</param>
    /// <param name="logger">Logger for cycle-level diagnostics.</param>
    /// <param name="leaseFactory">Creates the lease handles the runner contends with.</param>
    /// <param name="leaseTiming">Lease retry and verification intervals.</param>
    /// <param name="pollInterval">How often to run a polling cycle; defaults to 15 seconds. This is
    /// deliberately HALF of TriggerSchedulerService's 30-second look-back window: with interval ==
    /// window, any tick that runs even slightly late leaves a gap no window covers, and a cron
    /// occurrence landing in it never fires. Overlapping windows are safe - the occurrence's exact
    /// instant is the fire-ledger key, so it still fires once.</param>
    public TriggerSchedulerHostedService(
        IServiceScopeFactory scopeFactory,
        ILogger<TriggerSchedulerHostedService> logger,
        IDistributedLeaseFactory leaseFactory,
        LeaseTimingOptions leaseTiming,
        TimeSpan? pollInterval = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(15);
        _runner = new LeaseGuardedRunner(leaseFactory, LeaseName, leaseTiming, logger);
    }

    /// <summary>Gets whether this instance currently holds the scheduler lease (and so is the one polling).</summary>
    public bool IsLeader => _runner.IsLeader;

    /// <summary>Gets how many polling cycles this instance has started, successful or not (zero for an instance that never held the lease).</summary>
    public long CyclesRun => Interlocked.Read(ref _cycles);

    /// <summary>Gets how many times this instance has acquired the lease.</summary>
    public long LeaseAcquisitions => _runner.Acquisitions;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Hand the polling loop to the lease runner, which runs it only while this instance holds the lease.
    /// 2. The loop ticks on a PeriodicTimer (no drift under a slow cycle), creates a DI scope per tick and calls
    ///    ITriggerScheduler.RunPollingCycleAsync.
    /// 3. Logs (but never lets escape) an unexpected exception from a cycle - the next cycle re-evaluates every trigger
    ///    from a clean slate.
    /// 4. The lease runner cancels the loop's token when the lease is lost, so a former leader stops polling.
    /// </remarks>
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        _runner.RunAsync(PollAsync, stoppingToken);

    /// <summary>The guarded work: poll until the token is cancelled (by shutdown or by losing the lease).</summary>
    /// <param name="cancellationToken">Cancelled on shutdown or lease loss.</param>
    private async Task PollAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_pollInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    Interlocked.Increment(ref _cycles);
                    using var scope = _scopeFactory.CreateScope();
                    var scheduler = scope.ServiceProvider.GetRequiredService<ITriggerScheduler>();
                    await scheduler.RunPollingCycleAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Trigger scheduler polling cycle failed unexpectedly; will retry on the next tick.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown or lease loss.
        }
    }
}
