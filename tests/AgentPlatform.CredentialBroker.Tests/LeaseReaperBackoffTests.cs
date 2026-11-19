// File: LeaseReaperBackoffTests.cs
// Unit tests of the lease reaper's handling of records it cannot close (build-connector-credentials, CC-F05):
//   * more failing records than the batch size do not starve newer expired leases: a failed record gets an attempt count and a next-attempt time (back-off),
//     and the batch is ordered by attempts then expiry;
//   * a record is marked revoked IMMEDIATELY after the backend revoke succeeds, so a failing audit write (legacy row or platform event) can never keep a revoked
//     lease at the head of every sweep;
//   * a backed-off record is retried once its time has passed.

namespace AgentPlatform.CredentialBroker.Tests;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>Reaper back-off and ordering tests.</summary>
public sealed class LeaseReaperBackoffTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A backend whose revoke fails for every backend lease id that starts with "bad".</summary>
    private sealed class SelectiveBackend : ISecretBackend
    {
        public List<string> Revoked { get; } = new();

        public Task<CredentialLease> IssueAsync(TenantId tenantId, CredentialScope scope, TimeSpan ttl) => throw new NotSupportedException();

        public Task RevokeAsync(CredentialLease lease)
        {
            if (lease.BackendLeaseId.StartsWith("bad", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("simulated backend revoke failure");
            }

            Revoked.Add(lease.BackendLeaseId);
            return Task.CompletedTask;
        }
    }

    private static LeaseRecord Record(string backendId, DateTimeOffset expires, TenantId tenant) => new(
        Guid.NewGuid(), new RunId(Guid.NewGuid()), tenant, new CredentialScope("HttpApi", "invoke"), backendId, "agent-runner", expires.AddMinutes(-5), expires, null);

    private static (LeaseReaperService Reaper, FakeLeaseStore Store, SelectiveBackend Backend, FakeAuditLogger Audit, ManualTimeProvider Time) Build()
    {
        var store = new FakeLeaseStore();
        var backend = new SelectiveBackend();
        var audit = new FakeAuditLogger();
        var time = new ManualTimeProvider(Start);
        var reaper = new LeaseReaperService(store, backend, audit, new FakeBrokerAuditTrail(), time, NullLogger<LeaseReaperService>.Instance);
        return (reaper, store, backend, audit, time);
    }

    /// <summary>Five permanently failing records ahead of two healthy newer ones, batch of three: the healthy ones are closed within three sweeps, each failing one is tried once and backed off.</summary>
    [Fact]
    public async Task MoreFailingRecordsThanTheBatch_DoNotStarveNewerExpiredLeases()
    {
        var (reaper, store, backend, _, time) = Build();
        var tenant = new TenantId(Guid.NewGuid());
        for (var i = 0; i < 5; i++)
        {
            await store.AddAsync(Record("bad-" + i, Start.AddMinutes(-60 + i), tenant));
        }

        for (var i = 0; i < 2; i++)
        {
            await store.AddAsync(Record("good-" + i, Start.AddMinutes(-10 + i), tenant));
        }

        var closed = 0;
        for (var sweep = 0; sweep < 3; sweep++)
        {
            closed += await reaper.ReapExpiredAsync(3);
        }

        Assert.Equal(2, closed);
        Assert.Equal(2, backend.Revoked.Count(b => b.StartsWith("good", StringComparison.Ordinal)));
        var failing = store.Records.Where(r => r.BackendLeaseId.StartsWith("bad", StringComparison.Ordinal)).ToList();
        Assert.All(failing, r => Assert.Null(r.RevokedAt));
        Assert.All(failing, r => Assert.Equal(1, r.ReapAttempts));

        // Everything is backed off now: an immediate sweep touches nothing; after the back-off the failing records are tried again (attempts 2).
        Assert.Equal(0, await reaper.ReapExpiredAsync(3));
        Assert.All(store.Records.Where(r => r.BackendLeaseId.StartsWith("bad", StringComparison.Ordinal)), r => Assert.Equal(1, r.ReapAttempts));
        time.Advance(TimeSpan.FromMinutes(2));
        await reaper.ReapExpiredAsync(3);
        Assert.Equal(3, store.Records.Count(r => r.BackendLeaseId.StartsWith("bad", StringComparison.Ordinal) && r.ReapAttempts == 2));
    }

    /// <summary>A failing legacy audit row (and a failing platform audit event) after a successful revoke cannot keep the record outstanding: it is already marked revoked.</summary>
    [Fact]
    public async Task AFailingAuditWrite_AfterTheRevoke_DoesNotLeaveTheRecordOutstanding()
    {
        var (reaper, store, backend, audit, _) = Build();
        audit.FailWhen = _ => true;
        var record = Record("good-1", Start.AddMinutes(-3), new TenantId(Guid.NewGuid()));
        await store.AddAsync(record);

        var closed = await reaper.ReapExpiredAsync(10);

        Assert.Equal(1, closed);
        Assert.Contains("good-1", backend.Revoked);
        Assert.NotNull((await store.FindAsync(record.LeaseId))!.RevokedAt);
        Assert.Equal(0, await reaper.ReapExpiredAsync(10));
    }
}
