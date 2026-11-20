// File: LeaseTests.cs
// [IMAP][DB] QA-H1: the intake worker and the intake dispatcher over the REAL SQL lease (SqlDistributedLeaseFactory on the test database), not a stand-in:
//   * EmailIntakeWorkerTests.TwoWorkers_RealSqlLease_OneCycle: two workers start together (a barrier after listing); exactly ONE cycle row exists and every message is
//     Stored once;
//   * EmailIntakeWorkerTests.LeaseSessionKilled_CycleStopsLeaseLost: the lease holder's SQL session is KILLED (only a session of the test database: the guard filters on
//     DB_ID()) right after the first message commits; the cycle ends LEASE_LOST, nothing more is committed, no artifact is written after the loss, the lease is revoked;
//   * IntakeDispatcherLeaseTests: two IntakeDispatcherHostedService instances over one real lease: only the holder dispatches; killing the holder's session mid-batch
//     stops the batch at the next message, the old holder then reports LeaseLost and dispatches nothing, and the other instance takes over.

using System.Collections.Concurrent;
using System.Data;
using AgentPlatform.Coordination.Application;
using AgentPlatform.Coordination.Infrastructure;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using AgentPlatform.EmailIntake.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>Real-lease helpers.</summary>
internal static class RealLease
{
    /// <summary>Kills a session from a separate connection, but only a session of the TEST database (the owner's hosts hold leases on the same instance).</summary>
    /// <param name="sessionId">The session.</param>
    /// <returns>A task.</returns>
    /// <remarks>Steps: compare the session's database_id with DB_ID() of the test connection; refuse when it differs or the session is gone; otherwise KILL.</remarks>
    public static async Task KillAsync(int sessionId)
    {
        await using var admin = new SqlConnection(IntakeHarness.ConnectionString);
        await admin.OpenAsync();
        await using var guard = admin.CreateCommand();
        guard.CommandText = "SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE session_id = @S AND database_id = DB_ID();";
        guard.Parameters.AddWithValue("@S", sessionId);
        if ((int)(await guard.ExecuteScalarAsync())! != 1)
        {
            throw new InvalidOperationException($"Refusing to KILL session {sessionId}: it is not a session of the test database.");
        }

        await using var command = admin.CreateCommand();
        command.CommandText = $"KILL {sessionId};";
        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>The real lease factory, remembering every handle it creates (so a test can find the holder's session).</summary>
internal sealed class CapturingLeaseFactory : IDistributedLeaseFactory
{
    private readonly SqlDistributedLeaseFactory _inner = new(IntakeHarness.ConnectionString);

    /// <summary>The handles created.</summary>
    public ConcurrentQueue<SqlDistributedLease> Created { get; } = new();

    /// <inheritdoc/>
    public IDistributedLease Create(string name)
    {
        var lease = (SqlDistributedLease)_inner.Create(name);
        Created.Enqueue(lease);
        return lease;
    }

    /// <summary>The session of the handle that holds the lease now.</summary>
    public async Task<int> HolderSessionAsync()
    {
        foreach (var lease in Created)
        {
            if (lease.SessionId is { } session && await lease.IsStillHeldAsync(CancellationToken.None))
            {
                return session;
            }
        }

        throw new InvalidOperationException("No handle holds the lease.");
    }
}

/// <summary>An async barrier for N parties.</summary>
internal sealed class AsyncGate
{
    private readonly int _parties;
    private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _arrived;

    /// <summary>Creates the gate.</summary>
    public AsyncGate(int parties) => _parties = parties;

    /// <summary>Arrives and waits until every party has.</summary>
    public Task ArriveAsync()
    {
        if (Interlocked.Increment(ref _arrived) >= _parties)
        {
            _open.TrySetResult();
        }

        return _open.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}

/// <summary>The real runner store, listing only one intake, and waiting at a gate after listing (so two workers race for the lease together).</summary>
internal sealed class GatedRunnerStore : IIntakeRunnerStore
{
    private readonly SqlIntakeRunnerStore _inner = new(() => IntakeHarness.ConnectionString);
    private readonly Guid _intakeId;
    private readonly AsyncGate? _gate;

    /// <summary>Creates the store (every member not documented here passes straight through to the real store).</summary>
    /// <param name="intakeId">The only intake listed.</param>
    /// <param name="gate">The barrier both workers wait at after listing, or null.</param>
    public GatedRunnerStore(Guid intakeId, AsyncGate? gate)
    {
        _intakeId = intakeId;
        _gate = gate;
    }

    /// <summary>Lists the Running intakes, keeps only this test's one, then waits at the gate.</summary>
    /// <remarks>Steps: read the real list; filter to the intake; arrive at the barrier (when set) so both workers race for the lease together; return.</remarks>
    public async Task<IReadOnlyList<RunnerIntake>> ListRunningAsync(CancellationToken cancellationToken)
    {
        var list = (await _inner.ListRunningAsync(cancellationToken)).Where(i => i.IntakeId == _intakeId).ToList();
        if (_gate is not null)
        {
            await _gate.ArriveAsync();
        }

        return list;
    }

    public Task<RunnerIntake?> FindAsync(Guid tenantId, Guid intakeId, CancellationToken cancellationToken) => _inner.FindAsync(tenantId, intakeId, cancellationToken);

    public Task<MailboxConnectionView?> FindActiveConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) => _inner.FindActiveConnectionAsync(tenantId, connectionId, cancellationToken);

    public Task<Guid> StartCycleAsync(RunnerIntake intake, CancellationToken cancellationToken) => _inner.StartCycleAsync(intake, cancellationToken);

    public Task FinishCycleAsync(Guid cycleId, string resultCode, IntakeCycleCounts counts, CancellationToken cancellationToken) => _inner.FinishCycleAsync(cycleId, resultCode, counts, cancellationToken);

    public Task<bool> PauseAsync(Guid tenantId, Guid intakeId, string reason, CancellationToken cancellationToken) => _inner.PauseAsync(tenantId, intakeId, reason, cancellationToken);

    public Task<IntakeMailboxState?> GetMailboxStateAsync(Guid intakeId, CancellationToken cancellationToken) => _inner.GetMailboxStateAsync(intakeId, cancellationToken);

    public Task ResetMailboxStateAsync(Guid intakeId, long uidValidity, CancellationToken cancellationToken) => _inner.ResetMailboxStateAsync(intakeId, uidValidity, cancellationToken);

    public Task<int> RecordCycleOutcomeAsync(Guid intakeId, bool failed, CancellationToken cancellationToken) => _inner.RecordCycleOutcomeAsync(intakeId, failed, cancellationToken);
}

/// <summary>A message store that runs a callback right after the first successful commit and counts the commits tried after it.</summary>
internal sealed class AfterFirstCommitStore : IIntakeMessageStore
{
    private readonly IIntakeMessageStore _inner;
    private readonly Func<Task> _afterFirstCommit;
    private int _committed;

    /// <summary>Creates the store (every member not documented here passes straight through to the real store).</summary>
    /// <param name="inner">The real store.</param>
    /// <param name="afterFirstCommit">Runs once, right after the first successful commit.</param>
    public AfterFirstCommitStore(IIntakeMessageStore inner, Func<Task> afterFirstCommit)
    {
        _inner = inner;
        _afterFirstCommit = afterFirstCommit;
    }

    /// <summary>Commits tried after the callback ran.</summary>
    public int CommitsAfterCallback;

    /// <summary>Claims through the real store.</summary>
    public Task<ClaimResult> ClaimAsync(IntakeMessageKey key, Guid claimToken, CancellationToken cancellationToken) => _inner.ClaimAsync(key, claimToken, cancellationToken);

    public Task<bool> HasStoredContentAsync(Guid intakeId, string contentSha256, Guid excludingMessageId, CancellationToken cancellationToken) => _inner.HasStoredContentAsync(intakeId, contentSha256, excludingMessageId, cancellationToken);

    public Task<bool> HasMessageIdHeaderAsync(Guid intakeId, string messageIdHeaderSha256, Guid excludingMessageId, CancellationToken cancellationToken) => _inner.HasMessageIdHeaderAsync(intakeId, messageIdHeaderSha256, excludingMessageId, cancellationToken);

    /// <summary>Commits through the real store, counting attempts after the first commit and running the callback after it.</summary>
    /// <remarks>Steps: an attempt after the first commit is counted; commit for real; on the first success run the callback (the test kills the lease there); return the result.</remarks>
    public async Task<bool> CommitStoredAsync(StoredCommit commit, Func<CancellationToken, Task<bool>> leaseStillHeld, Func<CancellationToken, Task> writeAuditBeforeCommit, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _committed) > 0)
        {
            Interlocked.Increment(ref CommitsAfterCallback);
        }

        var committed = await _inner.CommitStoredAsync(commit, leaseStillHeld, writeAuditBeforeCommit, cancellationToken);
        if (committed && Interlocked.Increment(ref _committed) == 1)
        {
            await _afterFirstCommit();
        }

        return committed;
    }

    public Task<bool> SettleAsync(Guid messageId, Guid claimToken, Guid intakeId, long uid, string state, string reason, string? contentSha256, string? senderDomain, long sizeBytes, DateTimeOffset? receivedAt, CancellationToken cancellationToken) =>
        _inner.SettleAsync(messageId, claimToken, intakeId, uid, state, reason, contentSha256, senderDomain, sizeBytes, receivedAt, cancellationToken);

    public Task ReleaseClaimAsync(Guid messageId, Guid claimToken, CancellationToken cancellationToken) => _inner.ReleaseClaimAsync(messageId, claimToken, cancellationToken);

    public Task AbandonClaimAsync(Guid messageId, Guid claimToken, CancellationToken cancellationToken) => _inner.AbandonClaimAsync(messageId, claimToken, cancellationToken);

    public Task MarkServerDoneAsync(Guid messageId, CancellationToken cancellationToken) => _inner.MarkServerDoneAsync(messageId, cancellationToken);

    public Task<IReadOnlyList<UnmarkedMessage>> ListUnmarkedAsync(Guid intakeId, long uidValidity, int take, CancellationToken cancellationToken) => _inner.ListUnmarkedAsync(intakeId, uidValidity, take, cancellationToken);
}

/// <summary>QA-H1: the worker over the real SQL lease.</summary>
[Collection("GreenMailMailbox")]
public sealed class EmailIntakeWorkerTests
{
    /// <summary>QA-H1: two workers, one real lease, started together: exactly one cycle row, each of five messages Stored once, one artifact per message.</summary>
    [ImapFact]
    public async Task TwoWorkers_RealSqlLease_OneCycle()
    {
        Mailbox.Reset(Enumerable.Range(1, 5).Select(i => Mailbox.Invoice(i)).ToArray());
        var harness = await IntakeHarness.SeedAsync();
        var gate = new AsyncGate(2);
        var leases = new CapturingLeaseFactory();
        await using var provider = Provider(harness, null);

        var ran = await Task.WhenAll(
            Task.Run(() => Worker(harness, gate, leases, provider).RunOnceAsync(CancellationToken.None)),
            Task.Run(() => Worker(harness, gate, leases, provider).RunOnceAsync(CancellationToken.None)));

        Assert.Equal(1, ran.Sum());
        Assert.Equal(1, await CountCycles(harness));
        Assert.Equal(5, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Equal(5, await harness.CountAsync());
        Assert.Equal(5, harness.Artifacts.Stored.Count);
        Assert.Equal(5, harness.Artifacts.Stored.Values.Select(v => v.MessageId).Distinct().Count());
    }

    /// <summary>QA-H1, QA-L3: the holder's lease session is KILLED right after the first message commits: the cycle ends LEASE_LOST, no further commit is tried, no
    /// artifact is written after the loss, the credential lease is revoked; the other messages stay unprocessed for the next holder.</summary>
    [ImapFact]
    public async Task LeaseSessionKilled_CycleStopsLeaseLost()
    {
        Mailbox.Reset(Mailbox.Invoice(1), Mailbox.Invoice(2), Mailbox.Invoice(3));
        var harness = await IntakeHarness.SeedAsync();
        var leases = new CapturingLeaseFactory();
        var artifactsAtKill = -1;
        var store = new AfterFirstCommitStore(new SqlIntakeMessageStore(() => IntakeHarness.ConnectionString), async () =>
        {
            artifactsAtKill = harness.Artifacts.Stored.Count;
            await RealLease.KillAsync(await leases.HolderSessionAsync());
        });
        await using var provider = Provider(harness, store);

        Assert.Equal(1, await Worker(harness, null, leases, provider).RunOnceAsync(CancellationToken.None));

        Assert.Equal("LEASE_LOST", await IntakeHarness.ScalarAsync<string>("SELECT ResultCode FROM intake.IntakeCycles WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId));
        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Equal(0, store.CommitsAfterCallback);
        Assert.Equal(artifactsAtKill, harness.Artifacts.Stored.Count);
        Assert.Equal(harness.Credentials.Acquired, harness.Credentials.Revoked);
    }

    /// <summary>A real worker over the gated store, the given lease factory and the provider's cycle service.</summary>
    private static EmailIntakeWorker Worker(IntakeHarness harness, AsyncGate? gate, IDistributedLeaseFactory leases, ServiceProvider provider) =>
        new(new GatedRunnerStore(harness.IntakeId, gate), leases, provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, NullLogger<EmailIntakeWorker>.Instance);

    /// <summary>A provider whose scopes resolve the harness's cycle service (optionally over another message store).</summary>
    private static ServiceProvider Provider(IntakeHarness harness, IIntakeMessageStore? messages)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => harness.Cycle(messages: messages));
        return services.BuildServiceProvider();
    }

    /// <summary>The number of cycle rows of the intake.</summary>
    private static Task<int> CountCycles(IntakeHarness h) => IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM intake.IntakeCycles WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = h.IntakeId);
}

/// <summary>QA-H1: the dispatcher hosted service over the real SQL lease.</summary>
[Collection("Dispatcher")]
public sealed class IntakeDispatcherLeaseTests
{
    /// <summary>QA-H1: two dispatcher instances, one real lease, started together: exactly one dispatches (the other is NotLeader) and each message gets one item.</summary>
    [Fact]
    public async Task TwoDispatchers_RealSqlLease_OnlyHolderDispatches()
    {
        var h = await IntakeHarness.SeedAsync();
        var messages = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            messages.Add(await Dispatch.StoredAsync(h));
        }

        var leases = new CapturingLeaseFactory();
        await using var provider = Provider(new DelegatingDispatchStore(h.IntakeId));
        using var first = Host(leases, provider);
        using var second = Host(leases, provider);
        var gate = new AsyncGate(2);

        var outcomes = await Task.WhenAll(
            Task.Run(async () => { await gate.ArriveAsync(); return await first.RunPassAsync(CancellationToken.None); }),
            Task.Run(async () => { await gate.ArriveAsync(); return await second.RunPassAsync(CancellationToken.None); }));

        Assert.Single(outcomes, o => o == IntakeDispatcherPassOutcome.Dispatched);
        Assert.Single(outcomes, o => o == IntakeDispatcherPassOutcome.NotLeader);
        foreach (var m in messages)
        {
            Assert.Equal("Delivered:", await Dispatch.StateAsync(m));
            Assert.Equal(1, await Dispatch.ItemsAsync(m));
        }
    }

    /// <summary>QA-H1: the holder's session is KILLED after its first delivery: the batch stops at the next message (the rest stay Stored), the old holder's next pass is
    /// LeaseLost and delivers nothing, and the other instance then takes the lease and delivers the rest, each once.</summary>
    [Fact]
    public async Task LeaseSessionKilled_DispatchStopsAndOtherTakesOver()
    {
        var h = await IntakeHarness.SeedAsync();
        var messages = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            messages.Add(await Dispatch.StoredAsync(h, storedMinutesAgo: 3 - i));
        }

        var leases = new CapturingLeaseFactory();
        var store = new KillAfterFirstDelivery(h.IntakeId, async () => await RealLease.KillAsync(await leases.HolderSessionAsync()));
        await using var provider = Provider(store);
        using var holder = Host(leases, provider);
        using var other = Host(leases, provider);

        Assert.Equal(IntakeDispatcherPassOutcome.Dispatched, await holder.RunPassAsync(CancellationToken.None));
        Assert.Equal(new[] { "Delivered:", "Stored:", "Stored:" }, await Task.WhenAll(messages.Select(Dispatch.StateAsync)));

        Assert.Equal(IntakeDispatcherPassOutcome.LeaseLost, await holder.RunPassAsync(CancellationToken.None));
        Assert.Equal("Stored:", await Dispatch.StateAsync(messages[1]));

        Assert.Equal(IntakeDispatcherPassOutcome.Dispatched, await other.RunPassAsync(CancellationToken.None));
        foreach (var m in messages)
        {
            Assert.Equal("Delivered:", await Dispatch.StateAsync(m));
            Assert.Equal(1, await Dispatch.ItemsAsync(m));
        }
    }

    /// <summary>A real dispatcher hosted service (enabled) over the given lease factory and the provider's dispatcher.</summary>
    private static IntakeDispatcherHostedService Host(IDistributedLeaseFactory leases, ServiceProvider provider) => new(
        leases, provider.GetRequiredService<IServiceScopeFactory>(), new IntakeHousekeeping(() => IntakeHarness.ConnectionString),
        Options.Create(new EmailIntakeOptions { Enabled = true }), NullLogger<IntakeDispatcherHostedService>.Instance);

    /// <summary>A provider whose scopes resolve a dispatcher over the given store (stand-in permission and run starter).</summary>
    private static ServiceProvider Provider(IIntakeDispatchStore store)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => new IntakeDispatcherService(store, new FakeRunStarter(), new FakePermissions(), new RecordingAudit(), NullLogger<IntakeDispatcherService>.Instance));
        return services.BuildServiceProvider();
    }

    /// <summary>Runs a callback once, right after the first queue delivery.</summary>
    private sealed class KillAfterFirstDelivery : DelegatingDispatchStore
    {
        private readonly Func<Task> _afterFirst;
        private int _delivered;

        /// <summary>Creates the store limited to the intake.</summary>
        public KillAfterFirstDelivery(Guid intakeId, Func<Task> afterFirst)
            : base(intakeId) => _afterFirst = afterFirst;

        /// <summary>Delivers for real; after the first delivery runs the callback (the test kills the lease there).</summary>
        public override async Task<Guid?> DeliverToQueueAsync(Guid messageId, Guid queueId, string reference, string payloadJson, Guid newItemId, CancellationToken cancellationToken)
        {
            var item = await base.DeliverToQueueAsync(messageId, queueId, reference, payloadJson, newItemId, cancellationToken);
            if (item is not null && Interlocked.Increment(ref _delivered) == 1)
            {
                await _afterFirst();
            }

            return item;
        }
    }
}
