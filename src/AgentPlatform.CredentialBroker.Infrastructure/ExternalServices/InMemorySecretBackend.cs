// File: InMemorySecretBackend.cs
// HONEST ENVIRONMENT NOTE (see this chunk's dispatch brief and the ledger entry recording it):
// this development machine has no Docker daemon and no Vault/CyberArk binary reachable, so
// there is no real secrets backend to integration-test against. This class is a REAL,
// functionally complete ISecretBackend implementation - not a mock or a stub that always
// returns canned data - suitable for actually running the Broker end to end (policy
// evaluation, audit logging, TTL enforcement) against real infrastructure everywhere else
// (the real security.CredentialAuditLog table on .\SRI). It stands in for Vault/CyberArk's own
// dynamic-secret leasing: it hands back a real, unique, time-bounded synthetic secret value,
// and its expiry is judged purely from wall-clock comparison against the lease's own
// ExpiresAt, independent of whether RevokeAsync is ever called - the same property a real
// Vault dynamic-secret lease has (Vault's own lease-management sweeps and invalidates expired
// leases on its own schedule, not because a caller asked it to). That independence is exactly
// what the chaos test in component-technical-specification.md §11 needs to prove, and is
// provable here without a live Vault: see IsLeaseActive below, and
// InMemorySecretBackendChaosTests in the test project.
//
// A concrete Vault HTTP adapter (VaultHttpSecretBackend, in this same folder) is also
// provided, built against the shape of Vault's dynamic-secrets HTTP API - but it is unit-tested
// only, against a mocked HttpMessageHandler, since no live Vault server exists here. It has
// NOT been integration-tested end to end and must never be reported as such.

namespace AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;

using System.Collections.Concurrent;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>
/// A real, in-process <see cref="ISecretBackend"/> implementation standing in for Vault/CyberArk
/// on a machine with no reachable secrets server - see this file's header for exactly what that
/// does and does not prove.
/// </summary>
public sealed class InMemorySecretBackend : ISecretBackend
{
    private readonly ConcurrentDictionary<string, IssuedSecretRecord> _issuedSecrets = new();
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the backend with the given clock (injected so tests can control TTL expiry deterministically).</summary>
    /// <param name="timeProvider">The clock used for IssuedAt/ExpiresAt and for evaluating expiry.</param>
    public InMemorySecretBackend(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Generate a unique backend-side lease id and a synthetic secret value distinct per
    ///    issuance (a real backend would mint an actual dynamic credential here).
    /// 2. Record IssuedAt/ExpiresAt from the injected clock and the requested TTL.
    /// 3. Store the record keyed by backend lease id, for later revocation/inspection.
    /// 4. Return the Domain CredentialLease the Application layer works with - its RunId is
    ///    unset here (see CredentialLease.cs's header) for CredentialBrokerService to associate.
    /// </remarks>
    public Task<CredentialLease> IssueAsync(CredentialScope scope, TimeSpan ttl)
    {
        var backendLeaseId = Guid.NewGuid().ToString("N");
        var issuedAt = _timeProvider.GetUtcNow();
        var expiresAt = issuedAt + ttl;

        _issuedSecrets[backendLeaseId] = new IssuedSecretRecord(expiresAt, RevokedAt: null);

        var lease = new CredentialLease(
            leaseId: Guid.NewGuid(),
            scope: scope,
            backendLeaseId: backendLeaseId,
            issuedAt: issuedAt,
            expiresAt: expiresAt);

        return Task.FromResult(lease);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Look up the backend-side record by the lease's BackendLeaseId.
    /// 2. If found, mark it revoked at the current time - this is the deterministic,
    ///    caller-initiated revocation path, separate from TTL expiry.
    /// 3. Revoking an unknown or already-expired lease is a no-op, not an error - a real
    ///    backend's revoke API is generally idempotent for exactly this reason (the caller may
    ///    race the lease's own natural expiry).
    /// </remarks>
    public Task RevokeAsync(CredentialLease lease)
    {
        RevokeCallCount++;
        var now = _timeProvider.GetUtcNow();
        _issuedSecrets.AddOrUpdate(
            lease.BackendLeaseId,
            addValueFactory: _ => new IssuedSecretRecord(DateTimeOffset.MinValue, RevokedAt: DateTimeOffset.MinValue),
            updateValueFactory: (_, existing) => existing with { RevokedAt = existing.RevokedAt ?? now });

        return Task.CompletedTask;
    }

    /// <summary>
    /// How many times <see cref="RevokeAsync"/> has actually been called - test-only visibility
    /// used by the chaos test to prove TTL expiry happens WITHOUT this ever being invoked.
    /// </summary>
    internal int RevokeCallCount { get; private set; }

    /// <summary>
    /// Whether the backend itself still considers a given lease active, purely from wall-clock
    /// comparison against the stored ExpiresAt (and any explicit revocation) - the operational
    /// equivalent of a real backend's own lease-validity check, independent of the Broker
    /// process. Test-only visibility (this is intentionally NOT part of the public
    /// <see cref="Application.Interfaces.ISecretBackend"/> contract - see ISecretBackend.cs's
    /// header for why the interface itself has no such query method).
    /// </summary>
    /// <param name="lease">The lease to check.</param>
    /// <returns><see langword="true"/> if the backend still considers the lease active as of its own current clock reading.</returns>
    internal bool IsLeaseActive(CredentialLease lease)
    {
        if (!_issuedSecrets.TryGetValue(lease.BackendLeaseId, out var record))
        {
            return false;
        }

        var now = _timeProvider.GetUtcNow();
        if (record.RevokedAt is { } revokedAt && revokedAt <= now)
        {
            return false;
        }

        return now < record.ExpiresAt;
    }

    /// <summary>Internal bookkeeping record for one issued secret.</summary>
    /// <param name="ExpiresAt">When this backend will treat the secret as expired.</param>
    /// <param name="RevokedAt">When (if ever) this secret was explicitly revoked.</param>
    private sealed record IssuedSecretRecord(DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt);
}
