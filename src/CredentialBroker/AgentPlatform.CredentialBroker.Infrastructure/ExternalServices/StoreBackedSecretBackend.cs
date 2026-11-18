// File: StoreBackedSecretBackend.cs
// The Broker's ISecretBackend over the shared secrets seam (build-vault-secrets): the same adapters that serve platform secrets (HashiCorp,
// Azure Key Vault, CyberArk Conjur) serve customer credentials, chosen by the same configuration, but on a SEPARATE logical path (the Broker
// builds its store with the Secrets:Broker overrides, so it has its own path prefix and identity). Lease rules, scoping, TTL clamping and
// audit are unchanged: CredentialBrokerService still applies the policy, and this class only issues and revokes.
//   * A store that has the dynamic lease capability (ISecretLeaseStore; the HashiCorp adapter) issues a real dynamic credential lease through
//     it and revokes it there. The granted lifetime is clamped to the requested TTL.
//   * A store without it (static vaults) holds the credential as a secret named credentials/<target>/<scope>. Issuing proves the secret exists
//     and is readable (fail closed otherwise) and creates a lease whose expiry is the Broker's requested TTL; revoking marks the Broker lease
//     revoked only, because a static vault secret has nothing to revoke. The lease carries metadata only, never the value.
// No credential value, vault path or token is logged here.

namespace AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;

/// <summary>Issues and revokes Broker leases through the shared secret store adapters.</summary>
public sealed class StoreBackedSecretBackend : ISecretBackend
{
    private readonly ISecretStore _store;
    private readonly ISecretLeaseStore? _leases;
    private readonly TimeProvider _time;

    /// <summary>Creates the backend.</summary>
    /// <param name="store">The Broker's secret store (separate path prefix from the platform provider).</param>
    /// <param name="time">The clock.</param>
    /// <param name="leases">The store's dynamic lease capability, when it has one.</param>
    public StoreBackedSecretBackend(ISecretStore store, TimeProvider time, ISecretLeaseStore? leases = null)
    {
        _store = store;
        _time = time;
        _leases = leases ?? store as ISecretLeaseStore;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. With the lease capability: issue a dynamic lease for the scope, clamp its lifetime to the requested TTL, wrap it as a CredentialLease.
    /// 2. Without it: map the scope to credentials/&lt;target&gt;/&lt;scope&gt; (lower-case, validated), read it to prove it exists, and create a lease
    ///    expiring after the requested TTL with the secret's version as the backend lease id.
    /// A vault failure propagates (the Broker fails closed); no fabricated lease is ever returned.
    /// </remarks>
    public async Task<CredentialLease> IssueAsync(CredentialScope scope, TimeSpan ttl)
    {
        var issuedAt = _time.GetUtcNow();
        if (_leases is not null)
        {
            var grant = await _leases.IssueLeaseAsync(scope.TargetType, scope.ScopeName, CancellationToken.None).ConfigureAwait(false);
            var effective = grant.Lifetime < ttl ? grant.Lifetime : ttl;
            return new CredentialLease(Guid.NewGuid(), scope, grant.LeaseId, issuedAt, issuedAt + effective);
        }

        var name = new SecretName($"credentials/{scope.TargetType.ToLowerInvariant()}/{scope.ScopeName.ToLowerInvariant()}");
        var value = await _store.GetAsync(name, CancellationToken.None).ConfigureAwait(false);
        return new CredentialLease(Guid.NewGuid(), scope, $"static:{value.Version}", issuedAt, issuedAt + ttl);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: with the lease capability revoke the lease in the vault, passing the role from the lease's own scope so the store accepts only a
    /// lease id under that role's path (a foreign or malformed id is refused with no vault call); a static secret has nothing to revoke.
    /// </remarks>
    public Task RevokeAsync(CredentialLease lease) =>
        _leases is not null && !lease.BackendLeaseId.StartsWith("static:", StringComparison.Ordinal)
            ? _leases.RevokeLeaseAsync(lease.Scope.ScopeName, lease.BackendLeaseId, CancellationToken.None)
            : Task.CompletedTask;
}
