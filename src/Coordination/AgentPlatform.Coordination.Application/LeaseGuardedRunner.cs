// File: LeaseGuardedRunner.cs
// Runs a piece of work only while this instance holds a named lease, and stops that work promptly when the lease is lost.
//
// Life cycle (one runner per job, driven by a BackgroundService):
//   1. NOT HELD: create a lease handle, try to take it without waiting. Not granted: wait RetryInterval and try again.
//   2. HELD: first wait the takeover grace (see LeaseTimingOptions.TakeoverGrace) while still proving ownership, so a former
//      holder that is alive but has not yet noticed its loss has stopped its work; then start the guarded work with a token that
//      this runner can cancel. Every VerifyInterval ask the lease to prove
//      it is still held. The moment the proof fails (or the guarded work ends on its own), cancel the work token, WAIT for
//      the work to finish (so nothing guarded is still running when this instance stops being the leader), drop the
//      handle, and go back to step 1.
//   3. SHUTDOWN: the host's stopping token cancels everything; the lease is released on the way out.
// A crash releases the lease because the SQL implementation ties it to a database session. The runner never throws:
// failures of the guarded work or the store are logged and retried.

using Microsoft.Extensions.Logging;

namespace AgentPlatform.Coordination.Application;

/// <summary>Executes work under a named lease and cancels it on loss.</summary>
public sealed class LeaseGuardedRunner
{
    private readonly IDistributedLeaseFactory _factory;
    private readonly string _leaseName;
    private readonly LeaseTimingOptions _timing;
    private readonly ILogger _logger;
    private volatile bool _isLeader;
    private long _acquisitions;

    /// <summary>Creates the runner.</summary>
    /// <param name="factory">Creates lease handles.</param>
    /// <param name="leaseName">The lease this job contends for.</param>
    /// <param name="timing">Retry and verification intervals.</param>
    /// <param name="logger">Logger (leadership gained and lost are operationally significant events).</param>
    public LeaseGuardedRunner(IDistributedLeaseFactory factory, string leaseName, LeaseTimingOptions timing, ILogger logger)
    {
        _factory = factory;
        _leaseName = leaseName;
        _timing = timing;
        _logger = logger;
    }

    /// <summary>Gets whether this instance currently holds the lease and is running the guarded work.</summary>
    public bool IsLeader => _isLeader;

    /// <summary>Gets how many times this instance has acquired the lease since start.</summary>
    public long Acquisitions => Interlocked.Read(ref _acquisitions);

    /// <summary>Contends for the lease and runs <paramref name="guardedWork"/> while holding it, until <paramref name="stoppingToken"/> is cancelled.</summary>
    /// <param name="guardedWork">The work; it must observe its token and return promptly when cancelled.</param>
    /// <param name="stoppingToken">The host's stopping token.</param>
    /// <returns>A task that completes when the host is stopping and everything has been released.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Loop until stopped: create a handle and try to acquire it (no waiting).
    /// 2. Not granted: dispose the handle and sleep RetryInterval.
    /// 3. Granted: wait the takeover grace (verifying ownership), then run the work under a linked token, verifying ownership every VerifyInterval.
    /// 4. On loss or work completion: cancel the work, await it, mark not leader, dispose the handle.
    /// </remarks>
    public async Task RunAsync(Func<CancellationToken, Task> guardedWork, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var lease = _factory.Create(_leaseName);
            try
            {
                var acquired = false;
                try
                {
                    acquired = await lease.TryAcquireAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Lease {Lease}: acquire attempt failed; will retry.", _leaseName);
                }

                if (acquired)
                {
                    await HoldAndRunAsync(lease, guardedWork, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Host stopping.
            }
            finally
            {
                _isLeader = false;
                await DisposeQuietlyAsync(lease).ConfigureAwait(false);
            }

            try
            {
                await Task.Delay(_timing.RetryInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Host stopping.
            }
        }
    }

    /// <summary>Runs the guarded work while the lease is provably held; returns after the work has been stopped.</summary>
    /// <param name="lease">The held lease.</param>
    /// <param name="guardedWork">The work.</param>
    /// <param name="stoppingToken">The host's stopping token.</param>
    /// <remarks>
    /// Steps:
    /// 0. Wait the takeover grace (verifying ownership as it goes); lose the lease meanwhile and the work is never started.
    /// 1. Start the work under a linked token and mark this instance leader.
    /// 2. Wait for either the work to end or the next verification time.
    /// 3. At each verification, ask the lease to prove ownership; a false answer or any failure means lost.
    /// 4. In all exits, cancel the work token and await the work before returning.
    /// </remarks>
    private async Task HoldAndRunAsync(IDistributedLease lease, Func<CancellationToken, Task> guardedWork, CancellationToken stoppingToken)
    {
        using var workCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        Interlocked.Increment(ref _acquisitions);
        _logger.LogInformation("Lease {Lease}: acquired; waiting {Grace} before starting the guarded work.", _leaseName, _timing.EffectiveTakeoverGrace);
        if (!await WaitGraceAsync(lease, stoppingToken).ConfigureAwait(false))
        {
            return;
        }

        _isLeader = true;
        _logger.LogInformation("Lease {Lease}: this instance now runs the guarded work.", _leaseName);

        var work = Task.Run(() => guardedWork(workCts.Token), CancellationToken.None);
        try
        {
            while (!work.IsCompleted && !stoppingToken.IsCancellationRequested)
            {
                var verifyDelay = Task.Delay(_timing.VerifyInterval, stoppingToken);
                var finished = await Task.WhenAny(work, verifyDelay).ConfigureAwait(false);
                if (finished == work)
                {
                    break;
                }

                await verifyDelay.ConfigureAwait(false);
                bool held;
                try
                {
                    held = await lease.IsStillHeldAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Lease {Lease}: ownership check failed; treating the lease as lost.", _leaseName);
                    held = false;
                }

                if (!held)
                {
                    _logger.LogWarning("Lease {Lease}: LOST; stopping the guarded work.", _leaseName);
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Host stopping: fall through to stop the work.
        }
        finally
        {
            _isLeader = false;
            workCts.Cancel();
            try
            {
                await work.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected when the work observes its cancelled token.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lease {Lease}: the guarded work faulted.", _leaseName);
            }
        }
    }

    /// <summary>Waits the takeover grace, proving ownership every verification interval; false when the lease is lost or the host stops first.</summary>
    /// <param name="lease">The held lease.</param>
    /// <param name="stoppingToken">The host's stopping token.</param>
    private async Task<bool> WaitGraceAsync(IDistributedLease lease, CancellationToken stoppingToken)
    {
        var remaining = _timing.EffectiveTakeoverGrace;
        while (remaining > TimeSpan.Zero)
        {
            var step = remaining < _timing.VerifyInterval ? remaining : _timing.VerifyInterval;
            await Task.Delay(step, stoppingToken).ConfigureAwait(false);
            remaining -= step;
            bool held;
            try
            {
                held = await lease.IsStillHeldAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Lease {Lease}: ownership check failed during takeover; treating the lease as lost.", _leaseName);
                held = false;
            }

            if (!held)
            {
                _logger.LogWarning("Lease {Lease}: lost during the takeover grace; the guarded work was not started.", _leaseName);
                return false;
            }
        }

        return true;
    }

    /// <summary>Disposes a lease handle, swallowing any failure (the session ending releases it anyway).</summary>
    /// <param name="lease">The handle.</param>
    private async Task DisposeQuietlyAsync(IDistributedLease lease)
    {
        try
        {
            await lease.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Lease {Lease}: releasing the handle failed; the database session ending releases it.", _leaseName);
        }
    }
}
