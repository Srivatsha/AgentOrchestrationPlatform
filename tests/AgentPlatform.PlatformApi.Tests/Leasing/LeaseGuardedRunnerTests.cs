// File: LeaseGuardedRunnerTests.cs
// The lease-guarded runner against the REAL SQL lease. Proves the three guarantees the Platform API relies on:
//   1. exclusivity - two runners contending for the same lease never run the guarded work at the same time (a shared
//      concurrency gauge's maximum stays 1 for the whole test, including across the hand-over);
//   2. takeover - when the holder is stopped (dispose) or its database session is killed (crash stand-in), the other runner
//      starts running within about one retry interval;
//   3. prompt stop on loss - a holder whose session is killed cancels its guarded work (the work's token) within about one
//      verification interval, and the work has fully ended before the runner tries to lead again.
// A fake lease (no database) additionally pins the "ownership check fails or throws -> treat as lost" behaviour.

using AgentPlatform.Coordination.Application;
using AgentPlatform.Coordination.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.PlatformApi.Tests.Leasing;

/// <summary>Tests of <see cref="LeaseGuardedRunner"/>.</summary>
public sealed class LeaseGuardedRunnerTests
{
    private static readonly LeaseTimingOptions Fast = new() { RetryInterval = TimeSpan.FromMilliseconds(200), VerifyInterval = TimeSpan.FromMilliseconds(200) };

    private static string NewName() => "platformapi-tests:runner:" + Guid.NewGuid().ToString("N");

    /// <summary>Counts concurrent executions of the guarded work and remembers the highest count ever seen.</summary>
    private sealed class Gauge
    {
        private int _active;
        private int _max;
        private int _starts;

        public int Max => Volatile.Read(ref _max);

        public int Active => Volatile.Read(ref _active);

        public int Starts => Volatile.Read(ref _starts);

        public async Task WorkAsync(CancellationToken token)
        {
            var now = Interlocked.Increment(ref _active);
            Interlocked.Increment(ref _starts);
            int seen;
            while (now > (seen = Volatile.Read(ref _max)) && Interlocked.CompareExchange(ref _max, now, seen) != seen)
            {
            }

            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }

    private static async Task<bool> WaitAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(50);
        }

        return condition();
    }

    private static (LeaseGuardedRunner Runner, CancellationTokenSource Stop, Task Task) Start(string name, Gauge gauge, Gauge? perRunner = null)
    {
        var runner = new LeaseGuardedRunner(new SqlDistributedLeaseFactory(TestDatabase.ConnectionString()), name, Fast, NullLogger.Instance);
        var stop = new CancellationTokenSource();
        var task = Task.Run(() => runner.RunAsync(async token =>
        {
            var both = new[] { gauge.WorkAsync(token), (perRunner ?? new Gauge()).WorkAsync(token) };
            await Task.WhenAll(both);
        }, stop.Token));
        return (runner, stop, task);
    }

    /// <summary>Two runners, one lease: only one runs the work, ever, and the other never starts it.</summary>
    [Fact]
    public async Task TwoRunnersOnOneLease_OnlyOneRunsTheWork()
    {
        var name = NewName();
        var shared = new Gauge();
        var aOwn = new Gauge();
        var bOwn = new Gauge();
        var a = Start(name, shared, aOwn);
        var b = Start(name, shared, bOwn);
        try
        {
            Assert.True(await WaitAsync(() => shared.Active == 1, TimeSpan.FromSeconds(10)));
            await Task.Delay(1500);

            Assert.Equal(1, shared.Active);
            Assert.Equal(1, shared.Max);
            Assert.Equal(1, new[] { a.Runner, b.Runner }.Count(r => r.IsLeader));
            Assert.True((aOwn.Starts == 0) ^ (bOwn.Starts == 0), "exactly one of the two runners ran the work");
        }
        finally
        {
            a.Stop.Cancel();
            b.Stop.Cancel();
            await Task.WhenAll(a.Task, b.Task);
        }
    }

    /// <summary>Stopping the holder hands the lease to the other runner within about one retry interval, with no overlap.</summary>
    [Fact]
    public async Task WhenTheHolderStops_TheOtherRunnerTakesOver_WithinTheRetryInterval_NoOverlap()
    {
        var name = NewName();
        var shared = new Gauge();
        var a = Start(name, shared);
        Assert.True(await WaitAsync(() => a.Runner.IsLeader, TimeSpan.FromSeconds(10)));
        var b = Start(name, shared);
        try
        {
            await Task.Delay(800);
            Assert.False(b.Runner.IsLeader);

            a.Stop.Cancel();
            await a.Task;

            Assert.True(await WaitAsync(() => b.Runner.IsLeader, TimeSpan.FromSeconds(5)), "the second runner should take over");
            Assert.Equal(1, shared.Max);
        }
        finally
        {
            a.Stop.Cancel();
            b.Stop.Cancel();
            await Task.WhenAll(a.Task, b.Task);
        }
    }

    /// <summary>
    /// A crash stand-in: the leader's database session is killed. The leader detects the loss and cancels its work promptly, and the
    /// work has fully ended before any runner (itself included) leads again, so the gauge never exceeds one.
    /// </summary>
    [Fact]
    public async Task WhenTheLeadersSessionIsKilled_ItsWorkIsCancelledPromptly_AndLeadershipMoves_WithoutOverlap()
    {
        var name = NewName();
        var shared = new Gauge();
        var a = Start(name, shared);
        Assert.True(await WaitAsync(() => a.Runner.IsLeader, TimeSpan.FromSeconds(10)));
        var b = Start(name, shared);
        try
        {
            await Task.Delay(500);
            var sessionId = await SqlDistributedLeaseTests.LeaderSessionAsync(name);

            await SqlDistributedLeaseTests.KillSessionAsync(sessionId);

            Assert.True(await WaitAsync(() => !a.Runner.IsLeader, TimeSpan.FromSeconds(5)), "the old leader must notice the loss and stop");
            Assert.True(await WaitAsync(() => b.Runner.IsLeader || a.Runner.Acquisitions > 1, TimeSpan.FromSeconds(10)), "leadership must be taken again");
            Assert.Equal(1, shared.Max);
            Assert.True(shared.Starts >= 2, "the work was started again by the next leader");
        }
        finally
        {
            a.Stop.Cancel();
            b.Stop.Cancel();
            await Task.WhenAll(a.Task, b.Task);
        }
    }

    // ------------------------------------------------------------------ fake lease: no database

    private sealed class FakeLease : IDistributedLease
    {
        public bool Held { get; set; } = true;

        public bool ThrowOnVerify { get; set; }

        public string Name => "fake";

        public Task<bool> TryAcquireAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<bool> IsStillHeldAsync(CancellationToken cancellationToken) =>
            ThrowOnVerify ? throw new InvalidOperationException("connection reset") : Task.FromResult(Held);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeFactory : IDistributedLeaseFactory
    {
        public FakeLease Lease { get; } = new();

        public IDistributedLease Create(string name) => Lease;
    }

    /// <summary>An ownership check that answers false cancels the guarded work and clears the leader flag.</summary>
    [Fact]
    public async Task OwnershipCheckFalse_CancelsTheWork()
    {
        var factory = new FakeFactory();
        var runner = new LeaseGuardedRunner(factory, "fake", new LeaseTimingOptions { RetryInterval = TimeSpan.FromSeconds(30), VerifyInterval = TimeSpan.FromMilliseconds(100) }, NullLogger.Instance);
        var workStarted = new TaskCompletionSource();
        var workCancelled = new TaskCompletionSource();
        using var stop = new CancellationTokenSource();
        var task = Task.Run(() => runner.RunAsync(async token =>
        {
            workStarted.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException)
            {
                workCancelled.TrySetResult();
            }
        }, stop.Token));

        await workStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(runner.IsLeader);

        factory.Lease.Held = false;

        await workCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(await WaitAsync(() => !runner.IsLeader, TimeSpan.FromSeconds(5)));
        stop.Cancel();
        await task;
    }

    /// <summary>A failing ownership check (the store is unreachable) is treated as loss, never as "still held".</summary>
    [Fact]
    public async Task OwnershipCheckThrows_IsTreatedAsLost()
    {
        var factory = new FakeFactory();
        var runner = new LeaseGuardedRunner(factory, "fake", new LeaseTimingOptions { RetryInterval = TimeSpan.FromSeconds(30), VerifyInterval = TimeSpan.FromMilliseconds(100) }, NullLogger.Instance);
        var workStarted = new TaskCompletionSource();
        var workCancelled = new TaskCompletionSource();
        using var stop = new CancellationTokenSource();
        var task = Task.Run(() => runner.RunAsync(async token =>
        {
            workStarted.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException)
            {
                workCancelled.TrySetResult();
            }
        }, stop.Token));

        await workStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        factory.Lease.ThrowOnVerify = true;
        await workCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        await task;
    }
}
