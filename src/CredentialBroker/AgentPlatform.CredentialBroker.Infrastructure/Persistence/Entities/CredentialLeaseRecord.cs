// File: CredentialLeaseRecord.cs
// The EF Core mapped shape of security.CredentialLeases (migration 0049), this component's own table: one row per credential the Broker issued.
// There is deliberately NO column for the credential value: the secret is delivered once in the lease response and never stored.

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Entities;

/// <summary>EF Core mapped shape of one row in <c>security.CredentialLeases</c>.</summary>
public sealed class CredentialLeaseRecord
{
    /// <summary>Primary key: the Broker's own lease id.</summary>
    public Guid LeaseId { get; set; }

    /// <summary>The run the lease was issued for (FK to execution.RunHistory); null for a run-less probe lease (exactly one of RunId and ConnectionTestId is set).</summary>
    public Guid? RunId { get; set; }

    /// <summary>The connection test a probe lease was issued for (no foreign key, see migration 0051); null for a run lease.</summary>
    public Guid? ConnectionTestId { get; set; }

    /// <summary>The relational job a probe lease was issued for (no foreign key, see migration 0055); null otherwise.</summary>
    public Guid? RelationalJobId { get; set; }

    /// <summary>The email intake cycle of a probe lease (build-email-intake), or null.</summary>
    public Guid? IntakeCycleId { get; set; }

    /// <summary>The mailbox job of a probe lease (build-email-intake), or null.</summary>
    public Guid? MailboxJobId { get; set; }

    /// <summary>The run's tenant (FK to tenancy.Tenants).</summary>
    public Guid TenantId { get; set; }

    /// <summary>The scope's target type.</summary>
    public string TargetType { get; set; } = string.Empty;

    /// <summary>The scope's name.</summary>
    public string ScopeName { get; set; } = string.Empty;

    /// <summary>The backend's own lease id (an opaque id used to revoke, not a credential).</summary>
    public string BackendLeaseId { get; set; } = string.Empty;

    /// <summary>The service client id the lease was issued to.</summary>
    public string IssuedToClientId { get; set; } = string.Empty;

    /// <summary>When the backend issued the credential (UTC).</summary>
    public DateTime IssuedAt { get; set; }

    /// <summary>The effective expiry (UTC).</summary>
    public DateTime ExpiresAt { get; set; }

    /// <summary>When the lease was revoked (UTC), or null while outstanding.</summary>
    public DateTime? RevokedAt { get; set; }

    /// <summary>How many reaper sweeps failed to close this record (CC-F05). The one counter the reaper may update besides RevokedAt.</summary>
    public int ReapAttempts { get; set; }

    /// <summary>The earliest time the reaper retries a record whose revoke failed (UTC), or null.</summary>
    public DateTime? NextReapAt { get; set; }
}
