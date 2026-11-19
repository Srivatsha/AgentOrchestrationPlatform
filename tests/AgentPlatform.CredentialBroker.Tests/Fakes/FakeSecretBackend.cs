// File: FakeSecretBackend.cs
// A spy ISecretBackend used specifically to prove the deny-by-default / retry-storm guarantee:
// it counts how many times IssueAsync is actually invoked, so CredentialBrokerServiceTests can
// assert that count stays at zero across many concurrent Deny attempts. Deliberately separate
// from Infrastructure's real InMemorySecretBackend (which is exercised on its own merits by
// InMemorySecretBackendChaosTests) - this fake exists purely to make "never issues" assertable.
// build-connector-credentials: it also records the tenant of every issue, the leases it issued and revoked, can fail an issue, and can over-grant a
// lifetime (to prove the Broker clamps it).

namespace AgentPlatform.CredentialBroker.Tests.Fakes;

using System.Collections.Concurrent;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>An <see cref="ISecretBackend"/> fake that counts issuance/revocation calls.</summary>
public sealed class FakeSecretBackend : ISecretBackend
{
    /// <summary>The secret value every issued lease carries, so tests can search logs, audit rows and tables for it.</summary>
    public const string SecretValue = "fake-secret-value-0123456789";

    private int _issueCallCount;
    private int _revokeCallCount;
    private readonly ConcurrentQueue<CredentialLease> _issued = new();
    private readonly ConcurrentQueue<CredentialLease> _revoked = new();

    /// <summary>How many times <see cref="IssueAsync"/> has been called.</summary>
    public int IssueCallCount => _issueCallCount;

    /// <summary>How many times <see cref="RevokeAsync"/> has been called.</summary>
    public int RevokeCallCount => _revokeCallCount;

    /// <summary>The leases issued so far, in order.</summary>
    public IReadOnlyCollection<CredentialLease> Issued => _issued.ToArray();

    /// <summary>The leases revoked so far, in order.</summary>
    public IReadOnlyCollection<CredentialLease> Revoked => _revoked.ToArray();

    /// <summary>When set, <see cref="RevokeAsync"/> throws this instead of succeeding - simulates a backend outage.</summary>
    public Exception? RevokeFailure { get; set; }

    /// <summary>When set, <see cref="IssueAsync"/> throws this - simulates the vault being down.</summary>
    public Exception? IssueFailure { get; set; }

    /// <summary>When set, the issued lease lives this long whatever TTL was asked - simulates a vault granting more than requested.</summary>
    public TimeSpan? OverGrantLifetime { get; set; }

    /// <summary>When true, the issued lease carries no secret (a backend defect the Broker must refuse).</summary>
    public bool OmitSecret { get; set; }

    /// <inheritdoc/>
    public Task<CredentialLease> IssueAsync(TenantId tenantId, CredentialScope scope, TimeSpan ttl)
    {
        Interlocked.Increment(ref _issueCallCount);
        if (IssueFailure is { } failure)
        {
            throw failure;
        }

        var issuedAt = DateTimeOffset.UtcNow;
        var lease = new CredentialLease(
            Guid.NewGuid(), scope, Guid.NewGuid().ToString("N"), issuedAt, issuedAt + (OverGrantLifetime ?? ttl),
            OmitSecret ? null : new LeaseSecret(new Dictionary<string, string> { ["apiKey"] = SecretValue }));
        lease.AssociateTenant(tenantId);
        _issued.Enqueue(lease);
        return Task.FromResult(lease);
    }

    /// <inheritdoc/>
    public Task RevokeAsync(CredentialLease lease)
    {
        Interlocked.Increment(ref _revokeCallCount);
        _revoked.Enqueue(lease);
        if (RevokeFailure is { } failure)
        {
            throw failure;
        }

        return Task.CompletedTask;
    }
}
