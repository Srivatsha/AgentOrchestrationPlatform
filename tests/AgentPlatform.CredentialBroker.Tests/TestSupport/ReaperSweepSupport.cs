// File: ReaperSweepSupport.cs
// Test support for the lease reaper's shared-table sweep. security.CredentialLeases is shared by every test class of this project, and ReapExpiredAsync closes
// EVERY expired, unrevoked row it finds, so a test that relies on its own expired record staying put (or on being the one that closes it) must not run next to
// another sweep. Two defences: the classes that sweep or insert expired rows share one non-parallel xUnit collection, and a test that needs a deterministic
// sweep wraps the store in OnlyThisLease so its reaper sees one record only.

namespace AgentPlatform.CredentialBroker.Tests.TestSupport;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;

using Xunit;

/// <summary>Collection for every test class that runs a reaper sweep or inserts expired unrevoked lease rows; it never runs in parallel with any other collection.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ReaperSweepCollection
{
    /// <summary>Name used by [Collection].</summary>
    public const string Name = "Broker reaper sweep (shared lease table)";
}

/// <summary>A lease store whose expiry listing returns one lease only; everything else is the real store.</summary>
internal sealed class OnlyThisLease : ILeaseStore
{
    private readonly ILeaseStore _inner;
    private readonly Guid _leaseId;

    public OnlyThisLease(ILeaseStore inner, Guid leaseId)
    {
        _inner = inner;
        _leaseId = leaseId;
    }

    public Task AddAsync(LeaseRecord record) => _inner.AddAsync(record);

    public Task<LeaseRecord?> FindAsync(Guid leaseId) => _inner.FindAsync(leaseId);

    public Task MarkRevokedAsync(Guid leaseId, DateTimeOffset revokedAt) => _inner.MarkRevokedAsync(leaseId, revokedAt);

    public async Task<IReadOnlyList<LeaseRecord>> ListExpiredUnrevokedAsync(DateTimeOffset expiredBefore, int batchSize) =>
        (await _inner.ListExpiredUnrevokedAsync(expiredBefore, 100_000).ConfigureAwait(false)).Where(r => r.LeaseId == _leaseId).ToList();

    public Task RecordReapFailureAsync(Guid leaseId, DateTimeOffset nextAttemptAt) => _inner.RecordReapFailureAsync(leaseId, nextAttemptAt);

    public Task<bool> HasOutstandingProbeLeaseAsync(Guid connectionTestId) => _inner.HasOutstandingProbeLeaseAsync(connectionTestId);

    public Task<bool> HasOutstandingRelationalJobLeaseAsync(Guid relationalJobId) => _inner.HasOutstandingRelationalJobLeaseAsync(relationalJobId);

    public Task<bool> HasOutstandingIntakeLeaseAsync(Guid ownerId, bool isMailboxJob) => _inner.HasOutstandingIntakeLeaseAsync(ownerId, isMailboxJob);

    public Task<int> CountProbeLeasesAsync(TenantId tenantId, DateTimeOffset windowStart) => _inner.CountProbeLeasesAsync(tenantId, windowStart);
}
