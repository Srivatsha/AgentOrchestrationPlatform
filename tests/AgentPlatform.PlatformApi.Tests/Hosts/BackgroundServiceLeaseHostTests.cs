// File: BackgroundServiceLeaseHostTests.cs
// Two REAL Platform API hosts (two WebApplicationFactory instances, background services ON, sub-second intervals) against the
// real SQL Server, proving the singleton guarantee end to end:
//   - at any moment exactly one host leads the trigger scheduler and exactly one leads the SLA escalation sweep (each lease is
//     independent), the leader's cycle counter keeps growing, and the follower never runs a cycle at all;
//   - when the leading host is stopped, the other host takes over BOTH jobs within the retry interval and starts running cycles;
//   - when a leader's database session is killed (the crash stand-in) leadership is re-established, the work keeps running, and
//     the lease was provably acquired again;
//   - a host started with BackgroundServices:Enabled=false registers no background service and never contends for a lease.
// "Is leader" is the hosted service's own status, backed by the lease it really holds (see LeaseGuardedRunner); the cycle
// counters count real polling cycles / sweeps of the real scheduler and monitor.

using AgentPlatform.ApprovalsHitl.Infrastructure.Background;
using AgentPlatform.PlatformApi.Tests.Leasing;
using AgentPlatform.WorkflowRegistry.Infrastructure.Background;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>Leader election between two real Platform API hosts.</summary>
[Collection(PlatformHostCollection.Name)]
public sealed class BackgroundServiceLeaseHostTests
{
    private sealed record Pair(TriggerSchedulerHostedService Trigger, SlaMonitorHostedService Sla);

    private static Pair Services(PlatformHostFactory host) =>
        new(host.Services.GetRequiredService<TriggerSchedulerHostedService>(), host.Services.GetRequiredService<SlaMonitorHostedService>());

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

    private static bool ExactlyOneLeader(Pair a, Pair b) =>
        (a.Trigger.IsLeader ^ b.Trigger.IsLeader) && (a.Sla.IsLeader ^ b.Sla.IsLeader);

    /// <summary>Only one host runs the trigger scheduler and the SLA sweep; the follower runs none; the follower takes over when the leader stops.</summary>
    [Fact]
    public async Task OnlyOneHostRunsEachBackgroundJob_AndTheOtherTakesOverWhenItStops()
    {
        using var hostA = new PlatformHostFactory(backgroundServices: true);
        using var hostB = new PlatformHostFactory(backgroundServices: true);
        var a = Services(hostA);
        var b = Services(hostB);

        Assert.True(await WaitAsync(() => ExactlyOneLeader(a, b), TimeSpan.FromSeconds(15)), "exactly one host should lead each job");
        var triggerLeader = a.Trigger.IsLeader ? a.Trigger : b.Trigger;
        var triggerFollower = a.Trigger.IsLeader ? b.Trigger : a.Trigger;
        var slaLeader = a.Sla.IsLeader ? a.Sla : b.Sla;
        var slaFollower = a.Sla.IsLeader ? b.Sla : a.Sla;

        Assert.True(await WaitAsync(() => triggerLeader.CyclesRun >= 3 && slaLeader.SweepsRun >= 3, TimeSpan.FromSeconds(15)), "the leaders should be running cycles");
        await Task.Delay(1500);
        Assert.Equal(0, triggerFollower.CyclesRun);
        Assert.Equal(0, slaFollower.SweepsRun);
        Assert.Equal(0, triggerFollower.LeaseAcquisitions);
        Assert.True(ExactlyOneLeader(a, b), "leadership must stay with exactly one host");

        // Stop whichever host leads the trigger scheduler; the survivor must lead BOTH jobs and run them.
        var stopA = a.Trigger.IsLeader || a.Sla.IsLeader;
        var survivor = stopA ? b : a;
        var cyclesBefore = survivor.Trigger.CyclesRun;
        var sweepsBefore = survivor.Sla.SweepsRun;
        if (stopA)
        {
            hostA.Dispose();
        }
        else
        {
            hostB.Dispose();
        }

        Assert.True(await WaitAsync(() => survivor.Trigger.IsLeader && survivor.Sla.IsLeader, TimeSpan.FromSeconds(15)), "the surviving host should take over both jobs");
        Assert.True(await WaitAsync(() => survivor.Trigger.CyclesRun > cyclesBefore && survivor.Sla.SweepsRun > sweepsBefore, TimeSpan.FromSeconds(15)), "and run them");
    }

    /// <summary>A killed leader session (crash stand-in) is noticed; leadership is re-established and the lease is acquired again.</summary>
    [Fact]
    public async Task WhenTheLeadersSessionIsKilled_LeadershipIsReestablished_AndTheWorkContinues()
    {
        using var hostA = new PlatformHostFactory(backgroundServices: true);
        using var hostB = new PlatformHostFactory(backgroundServices: true);
        var a = Services(hostA);
        var b = Services(hostB);
        Assert.True(await WaitAsync(() => ExactlyOneLeader(a, b), TimeSpan.FromSeconds(15)));
        var acquisitionsBefore = a.Trigger.LeaseAcquisitions + b.Trigger.LeaseAcquisitions;
        var cyclesBefore = a.Trigger.CyclesRun + b.Trigger.CyclesRun;

        // The session that HOLDS the lease (granted APPLICATION lock), not merely any session carrying the lease's application name.
        var session = await SqlDistributedLeaseTests.LeaderSessionAsync(TriggerSchedulerHostedService.LeaseName);
        Assert.True(session > 0, "the lease holder's session must be found");
        await SqlDistributedLeaseTests.KillSessionAsync(session);

        Assert.True(await WaitAsync(() => a.Trigger.LeaseAcquisitions + b.Trigger.LeaseAcquisitions > acquisitionsBefore, TimeSpan.FromSeconds(15)), "the lease must be acquired again after the loss");
        Assert.True(await WaitAsync(() => a.Trigger.IsLeader ^ b.Trigger.IsLeader, TimeSpan.FromSeconds(15)), "exactly one leader again");
        Assert.True(await WaitAsync(() => a.Trigger.CyclesRun + b.Trigger.CyclesRun > cyclesBefore + 2, TimeSpan.FromSeconds(15)), "the scheduler keeps running");
    }

    /// <summary>Samples both hosts' leader flags every 10 ms and records any instant at which both claimed the same job.</summary>
    private sealed class OverlapSampler : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private int _violations;
        private int _samples;

        public OverlapSampler(Pair a, Pair b)
        {
            _loop = Task.Run(async () =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    if ((a.Trigger.IsLeader && b.Trigger.IsLeader) || (a.Sla.IsLeader && b.Sla.IsLeader))
                    {
                        Interlocked.Increment(ref _violations);
                    }

                    Interlocked.Increment(ref _samples);
                    try
                    {
                        await Task.Delay(10, _stop.Token);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            });
        }

        public int Violations => Volatile.Read(ref _violations);

        public int Samples => Volatile.Read(ref _samples);

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            await _loop;
            _stop.Dispose();
        }
    }

    /// <summary>Across the steady state, a graceful stop of the leader and the kill of the next leader's session, the two hosts' IsLeader flags are never true together for the same job.</summary>
    [Fact]
    public async Task LeaderFlags_AreNeverBothTrue_AcrossStopAndKillPhases()
    {
        using var hostA = new PlatformHostFactory(backgroundServices: true);
        using var hostB = new PlatformHostFactory(backgroundServices: true);
        var a = Services(hostA);
        var b = Services(hostB);
        await using var sampler = new OverlapSampler(a, b);
        Assert.True(await WaitAsync(() => ExactlyOneLeader(a, b), TimeSpan.FromSeconds(15)));
        await Task.Delay(1000);

        // Kill phase: the holder's session dies; the lease moves (or is re-won) without both flags ever being set.
        var acquisitionsBefore = a.Trigger.LeaseAcquisitions + b.Trigger.LeaseAcquisitions;
        var session = await SqlDistributedLeaseTests.LeaderSessionAsync(TriggerSchedulerHostedService.LeaseName);
        Assert.True(session > 0);
        await SqlDistributedLeaseTests.KillSessionAsync(session);
        Assert.True(await WaitAsync(() => a.Trigger.LeaseAcquisitions + b.Trigger.LeaseAcquisitions > acquisitionsBefore, TimeSpan.FromSeconds(15)));
        Assert.True(await WaitAsync(() => ExactlyOneLeader(a, b), TimeSpan.FromSeconds(15)));
        await Task.Delay(1000);

        // Stop phase: dispose the current leader of both jobs; the survivor takes over.
        var stopA = a.Trigger.IsLeader || a.Sla.IsLeader;
        var survivor = stopA ? b : a;
        if (stopA)
        {
            hostA.Dispose();
        }
        else
        {
            hostB.Dispose();
        }

        Assert.True(await WaitAsync(() => survivor.Trigger.IsLeader && survivor.Sla.IsLeader, TimeSpan.FromSeconds(15)));
        await Task.Delay(500);

        Assert.True(sampler.Samples > 100, $"the sampler ran only {sampler.Samples} times");
        Assert.Equal(0, sampler.Violations);
    }

    /// <summary>A host with background services switched off registers neither service and never takes a lease.</summary>
    [Fact]
    public async Task WhenBackgroundServicesAreDisabled_NoBackgroundServiceIsRegistered_AndNoLeaseIsTaken()
    {
        using var host = new PlatformHostFactory(backgroundServices: false);
        _ = host.Services;

        Assert.Null(host.Services.GetService<TriggerSchedulerHostedService>());
        Assert.Null(host.Services.GetService<SlaMonitorHostedService>());
        Assert.DoesNotContain(host.Services.GetServices<IHostedService>(), s => s is TriggerSchedulerHostedService or SlaMonitorHostedService);

        // A decoy holder of the real lease name in tempdb (the owner's dev API on the same instance) must not be counted.
        var decoyConnection = new SqlConnectionStringBuilder(TestDatabase.ConnectionString()) { InitialCatalog = "tempdb" }.ConnectionString;
        await using var decoy = new AgentPlatform.Coordination.Infrastructure.SqlDistributedLease(TriggerSchedulerHostedService.LeaseName, decoyConnection);
        Assert.True(await decoy.TryAcquireAsync(CancellationToken.None));

        await using var admin = new SqlConnection(TestDatabase.ConnectionString());
        await admin.OpenAsync();
        await using var command = admin.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE program_name LIKE 'AgentPlatform.Lease:platformapi:%' AND database_id = DB_ID();";
        Assert.Equal(0, (int)(await command.ExecuteScalarAsync())!);
    }
}
