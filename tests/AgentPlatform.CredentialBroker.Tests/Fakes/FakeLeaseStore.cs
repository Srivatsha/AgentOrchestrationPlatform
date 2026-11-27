// File: FakeLeaseStore.cs
// An in-memory ILeaseStore for the unit tests of CredentialBrokerService and the reaper. It can be told to fail the next insert, to prove that a
// failed record write issues nothing. The REAL store (EfLeaseStore over security.CredentialLeases) is exercised by the integration tests.

namespace AgentPlatform.CredentialBroker.Tests.Fakes;

using System.Collections.Concurrent;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;

/// <summary>An <see cref="ILeaseStore"/> backed by a dictionary.</summary>
public sealed class FakeLeaseStore : ILeaseStore
{
    private readonly ConcurrentDictionary<Guid, LeaseRecord> _records = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _nextReap = new();

    /// <summary>When set, <see cref="AddAsync"/> throws this and stores nothing.</summary>
    public Exception? AddFailure { get; set; }

    /// <summary>Every record held, in no particular order.</summary>
    public IReadOnlyCollection<LeaseRecord> Records => _records.Values.ToArray();

    /// <inheritdoc/>
    public Task AddAsync(LeaseRecord record)
    {
        if (AddFailure is { } failure)
        {
            throw failure;
        }

        _records[record.LeaseId] = record;
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<LeaseRecord?> FindAsync(Guid leaseId) =>
        Task.FromResult(_records.TryGetValue(leaseId, out var record) ? record : null);

    /// <inheritdoc/>
    public Task MarkRevokedAsync(Guid leaseId, DateTimeOffset revokedAt)
    {
        _records.AddOrUpdate(leaseId, _ => throw new KeyNotFoundException(), (_, existing) => existing.RevokedAt is null ? existing with { RevokedAt = revokedAt } : existing);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<LeaseRecord>> ListExpiredUnrevokedAsync(DateTimeOffset expiredBefore, int batchSize) =>
        Task.FromResult<IReadOnlyList<LeaseRecord>>(_records.Values
            .Where(r => r.RevokedAt is null && r.ExpiresAt <= expiredBefore && (!_nextReap.TryGetValue(r.LeaseId, out var next) || next <= expiredBefore))
            .OrderBy(r => r.ReapAttempts)
            .ThenBy(r => r.ExpiresAt)
            .Take(batchSize)
            .ToList());

    /// <inheritdoc/>
    public Task RecordReapFailureAsync(Guid leaseId, DateTimeOffset nextAttemptAt)
    {
        _records.AddOrUpdate(leaseId, _ => throw new KeyNotFoundException(), (_, existing) => existing with { ReapAttempts = existing.ReapAttempts + 1 });
        _nextReap[leaseId] = nextAttemptAt;
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<bool> HasOutstandingProbeLeaseAsync(Guid connectionTestId) =>
        Task.FromResult(_records.Values.Any(r => r.ConnectionTestId == connectionTestId && r.RevokedAt is null));

    /// <inheritdoc/>
    public Task<bool> HasOutstandingIntakeLeaseAsync(Guid ownerId, bool isMailboxJob) =>
        Task.FromResult(_records.Values.Any(r => (isMailboxJob ? r.MailboxJobId : r.IntakeCycleId) == ownerId && r.RevokedAt is null));

    public Task<bool> HasOutstandingRelationalJobLeaseAsync(Guid relationalJobId) =>
        Task.FromResult(_records.Values.Any(r => r.RelationalJobId == relationalJobId && r.RevokedAt is null));

    /// <summary>The relational job ids that are QueryTest jobs (the real store reads the job kind from the jobs table).</summary>
    public HashSet<Guid> QueryTestJobIds { get; } = new();

    /// <summary>The relational job ids that are LinkLoginCheck jobs (the real store reads the job kind from the jobs table).</summary>
    public HashSet<Guid> LinkLoginCheckJobIds { get; } = new();

    /// <inheritdoc/>
    public Task<int> CountProbeLeasesAsync(AgentPlatform.CredentialBroker.Domain.ValueObjects.TenantId tenantId, DateTimeOffset windowStart) =>
        Task.FromResult(_records.Values.Count(r => (r.ConnectionTestId is not null || (r.RelationalJobId is { } job && !QueryTestJobIds.Contains(job) && !LinkLoginCheckJobIds.Contains(job))) && r.TenantId == tenantId && r.IssuedAt >= windowStart));

    /// <inheritdoc/>
    public Task<int> CountLinkLoginCheckLeasesAsync(AgentPlatform.CredentialBroker.Domain.ValueObjects.TenantId tenantId, DateTimeOffset windowStart) =>
        Task.FromResult(_records.Values.Count(r => r.RelationalJobId is { } job && LinkLoginCheckJobIds.Contains(job) && r.TenantId == tenantId && r.IssuedAt >= windowStart));

    /// <inheritdoc/>
    public Task<int> CountQueryTestLeasesAsync(AgentPlatform.CredentialBroker.Domain.ValueObjects.TenantId tenantId, DateTimeOffset windowStart) =>
        Task.FromResult(_records.Values.Count(r => r.RelationalJobId is { } job && QueryTestJobIds.Contains(job) && r.TenantId == tenantId && r.IssuedAt >= windowStart));
}
