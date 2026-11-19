// File: ISecretIssuer.cs
// ISP split of the backend contract: a caller that only ever needs to issue (never revoke)
// depends on this alone. component-technical-specification.md §11 names this split explicitly
// under "ISP": "ISecretIssuer and ISecretRevoker are separate - a monitoring job that only
// needs to check active leases doesn't depend on issuance capability." ISecretBackend (the
// spec's literal interface callers actually code against) composes both. Signature kept
// character-for-character identical to §11's own ISecretBackend.IssueAsync text - see
// CredentialLease.cs's header for why RunId is deliberately absent here and associated later.
//
// build-connector-credentials (E1, VS-11): the spec's literal signature IssueAsync(CredentialScope scope, TimeSpan ttl) gains a leading TenantId.
// A credential scope is (target type, scope name) with no tenant, so without it two tenants naming the same scope would resolve to the same vault
// secret or role. The backend now resolves every secret and role from (tenant, target type, scope name). This is the one deliberate deviation from
// the §11 signature, recorded in the component's docs; the owner's tenant-binding decision (2026-11-18, E1) requires it.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>Issues short-lived dynamic secrets from a concrete secrets backend.</summary>
public interface ISecretIssuer
{
    /// <summary>
    /// Requests a dynamic/short-lived secret from the backend, scoped to the minimum
    /// permissions the target system requires.
    /// </summary>
    /// <param name="tenantId">The tenant the credential is for: the secret or role is resolved from (tenant, target type, scope name), never from the scope alone.</param>
    /// <param name="scope">What the secret should grant access to.</param>
    /// <param name="ttl">
    /// The time-to-live to request. The backend is the final authority on the credential's
    /// actual expiry (its own TTL enforcement is the defense-in-depth backstop this component's
    /// checklist requires) - a real backend returns a lease whose life is the SHORTEST of what the vault granted and
    /// this value, never a longer one.
    /// </param>
    /// <returns>
    /// The issued lease, including the backend's own lease id for later revocation, the tenant it belongs to, and the issued credential value
    /// (<see cref="CredentialLease.Secret"/>). Its <see cref="CredentialLease.RunId"/> is unset - the backend has no concept of "our" runs;
    /// the caller (<c>CredentialBrokerService</c>) associates it immediately afterward.
    /// </returns>
    Task<CredentialLease> IssueAsync(TenantId tenantId, CredentialScope scope, TimeSpan ttl);
}
