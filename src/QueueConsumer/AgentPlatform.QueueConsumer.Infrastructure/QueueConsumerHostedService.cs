// File: QueueConsumerHostedService.cs
// The hosted service that runs QueueConsumerCycle on a fixed interval, in the Platform API, beside the trigger scheduler (build-queue-consumer). Several API instances may each
// host one; a SQL lease (AgentPlatform.Coordination) guarantees that only ONE of them runs cycles at a time, a non-leader only retries the lease, and a crashed leader's lease frees
// itself so another instance takes over. Even two cycles racing (a lease hand-over) cannot double-start: the claim is one conditional UPDATE under a per-trigger lock, the link is
// unique per (item, attempt) and the start is idempotent per (item, attempt). Kept thin: all logic is in QueueConsumerCycle; this class is the timing loop and one DI scope per cycle.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using AgentPlatform.Coordination.Application;
using AgentPlatform.QueueConsumer.Application;

namespace AgentPlatform.QueueConsumer.Infrastructure;

/// <summary>Runs the queue worker cycle on a timer, only while this instance holds the queue-consumer lease.</summary>
public sealed class QueueConsumerHostedService : BackgroundService
{
    /// <summary>The lease name every Platform API instance contends for to be the one queue worker.</summary>
    public const string LeaseName = "platformapi:queue-consumer";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<QueueConsumerHostedService> _logger;
    private readonly LeaseGuardedRunner _runner;
    private readonly TimeSpan _pollInterval;
    private long _cycles;

    /// <summary>Creates the hosted service.</summary>
    /// <param name="scopeFactory">Creates one DI scope per cycle.</param>
    /// <param name="logger">Cycle-level diagnostics.</param>
    /// <param name="leaseFactory">Creates the lease handles the runner contends with.</param>
    /// <param name="leaseTiming">Lease retry and verification intervals.</param>
    /// <param name="options">Carries the poll interval.</param>
    public QueueConsumerHostedService(
        IServiceScopeFactory scopeFactory,
        ILogger<QueueConsumerHostedService> logger,
        IDistributedLeaseFactory leaseFactory,
        LeaseTimingOptions leaseTiming,
        QueueConsumerOptions options)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _pollInterval = options.PollInterval;
        _runner = new LeaseGuardedRunner(leaseFactory, LeaseName, leaseTiming, logger);
    }

    /// <summary>Gets whether this instance currently holds the queue-consumer lease.</summary>
    public bool IsLeader => _runner.IsLeader;

    /// <summary>Gets how many cycles this instance has started.</summary>
    public long CyclesRun => Interlocked.Read(ref _cycles);

    /// <summary>Gets how many times this instance has acquired the lease.</summary>
    public long LeaseAcquisitions => _runner.Acquisitions;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Hand the polling loop to the lease runner, which runs it only while this instance holds the lease and cancels it when the lease is lost.
    /// </remarks>
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => _runner.RunAsync(PollAsync, stoppingToken);

    /// <summary>The guarded work: run a cycle every interval until cancelled (shutdown or lease loss).</summary>
    /// <param name="cancellationToken">Cancelled on shutdown or lease loss.</param>
    /// <remarks>
    /// Steps:
    /// 1. Tick on a PeriodicTimer (no drift under a slow cycle).
    /// 2. Per tick, create a DI scope and run QueueConsumerCycle.RunCycleAsync.
    /// 3. Log (never let escape) an unexpected exception: the next cycle starts from a clean slate.
    /// </remarks>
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
                    await scope.ServiceProvider.GetRequiredService<QueueConsumerCycle>().RunCycleAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError("Queue consumer cycle failed unexpectedly ({FailureType}); will retry on the next tick.", ex.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown or lease loss.
        }
    }
}
