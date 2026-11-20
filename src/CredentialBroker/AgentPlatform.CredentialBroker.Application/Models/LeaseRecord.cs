// File: LeaseRecord.cs
// One row of security.CredentialLeases as the Application layer sees it: everything needed to revoke an issued credential later (by LeaseId alone),
// to check who may revoke it, and to let the reaper find it after expiry. It deliberately has NO secret value: the credential is delivered once in
// the lease response and never stored.

namespace AgentPlatform.CredentialBroker.Application.Models;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>The persisted record of one issued credential lease.</summary>
/// <param name="LeaseId">This broker's own lease identifier (primary key).</param>
/// <param name="RunId">The run the lease was issued for; null for a run-less probe lease (exactly one of RunId and ConnectionTestId is set).</param>
/// <param name="TenantId">The run's tenant.</param>
/// <param name="Scope">The (target type, scope name) the lease grants.</param>
/// <param name="BackendLeaseId">The backend's own lease id, used to revoke at the vault (an opaque id, not a credential).</param>
/// <param name="IssuedToClientId">The service client id the lease was issued to; only that client may revoke it.</param>
/// <param name="IssuedAt">When the backend issued the credential.</param>
/// <param name="ExpiresAt">The effective expiry: min(vault grant, requested TTL, Broker maximum). The reaper revokes unrevoked records past it.</param>
/// <param name="RevokedAt">When the lease was revoked, or null while it is outstanding.</param>
/// <param name="ConnectionTestId">The connection test a probe lease was issued for; null for a run lease.</param>
/// <param name="RelationalJobId">The relational Test or Introspection job a probe lease was issued for (build-connection-wizard W31); null otherwise. Exactly one of RunId, ConnectionTestId, RelationalJobId, IntakeCycleId and MailboxJobId is set.</param>
/// <param name="IntakeCycleId">The email intake cycle a probe lease was issued for (build-email-intake); null otherwise.</param>
/// <param name="MailboxJobId">The mailbox Test or Discover job a probe lease was issued for (build-email-intake); null otherwise.</param>
/// <param name="ReapAttempts">How many sweeps failed to close this record (CC-F05); used to order the reaper's batch and back off a record that keeps failing.</param>
public sealed record LeaseRecord(
    Guid LeaseId,
    RunId? RunId,
    TenantId TenantId,
    CredentialScope Scope,
    string BackendLeaseId,
    string IssuedToClientId,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? RevokedAt,
    Guid? ConnectionTestId = null,
    int ReapAttempts = 0,
    Guid? RelationalJobId = null,
    Guid? IntakeCycleId = null,
    Guid? MailboxJobId = null);
