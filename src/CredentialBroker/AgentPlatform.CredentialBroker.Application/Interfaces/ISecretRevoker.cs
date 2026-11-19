// File: ISecretRevoker.cs
// ISP split of the backend contract - see ISecretIssuer.cs's header for the full rationale.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Domain.Entities;

/// <summary>Revokes a previously issued dynamic secret from a concrete secrets backend.</summary>
public interface ISecretRevoker
{
    /// <summary>
    /// Requests deterministic, immediate revocation of a previously issued lease. Callers must
    /// not assume this call succeeding is the only thing standing between the lease and
    /// continued access - the backend's own TTL (see <see cref="ISecretIssuer.IssueAsync"/>) is
    /// the backstop for exactly the case where this call never runs at all (e.g. the Broker
    /// process crashes before it can be made).
    /// </summary>
    /// <param name="lease">The lease to revoke; it must carry its tenant (<see cref="CredentialLease.TenantId"/>) so the tenant-bound role can be rebuilt.</param>
    Task RevokeAsync(CredentialLease lease);
}
