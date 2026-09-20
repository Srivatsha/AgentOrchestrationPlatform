// File: FakeSecretBackend.cs
// A spy ISecretBackend used specifically to prove the deny-by-default / retry-storm guarantee:
// it counts how many times IssueAsync is actually invoked, so CredentialBrokerServiceTests can
// assert that count stays at zero across many concurrent Deny attempts. Deliberately separate
// from Infrastructure's real InMemorySecretBackend (which is exercised on its own merits by
// InMemorySecretBackendChaosTests) - this fake exists purely to make "never issues" assertable.

namespace AgentPlatform.CredentialBroker.Tests.Fakes;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>An <see cref="ISecretBackend"/> fake that counts issuance/revocation calls.</summary>
public sealed class FakeSecretBackend : ISecretBackend
{
    private int _issueCallCount;
    private int _revokeCallCount;

    /// <summary>How many times <see cref="IssueAsync"/> has been called.</summary>
    public int IssueCallCount => _issueCallCount;

    /// <summary>How many times <see cref="RevokeAsync"/> has been called.</summary>
    public int RevokeCallCount => _revokeCallCount;

    /// <summary>When set, <see cref="RevokeAsync"/> throws this instead of succeeding - simulates a backend outage.</summary>
    public Exception? RevokeFailure { get; set; }

    /// <inheritdoc/>
    public Task<CredentialLease> IssueAsync(CredentialScope scope, TimeSpan ttl)
    {
        Interlocked.Increment(ref _issueCallCount);
        var issuedAt = DateTimeOffset.UtcNow;
        var lease = new CredentialLease(Guid.NewGuid(), scope, Guid.NewGuid().ToString("N"), issuedAt, issuedAt + ttl);
        return Task.FromResult(lease);
    }

    /// <inheritdoc/>
    public Task RevokeAsync(CredentialLease lease)
    {
        Interlocked.Increment(ref _revokeCallCount);
        if (RevokeFailure is { } failure)
        {
            throw failure;
        }

        return Task.CompletedTask;
    }
}
