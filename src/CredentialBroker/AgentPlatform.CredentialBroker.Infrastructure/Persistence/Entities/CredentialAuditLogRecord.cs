// File: CredentialAuditLogRecord.cs
// The EF Core mapped shape of security.CredentialAuditLog (data-model-specification.md §4.5,
// §8.5) - this component's OWN table, the only one it writes to. Every row is an INSERT;
// nothing in this component ever loads a row back out of the database to mutate it (the real
// DENY UPDATE/DELETE grant on this table at the SQL Server level, applied for real by
// build-data-model-migrations, would reject an UPDATE anyway - this shape simply never
// attempts one).

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Entities;

/// <summary>EF Core mapped shape of one row in <c>security.CredentialAuditLog</c>.</summary>
public sealed class CredentialAuditLogRecord
{
    /// <summary>Primary key.</summary>
    public Guid AuditId { get; set; }

    /// <summary>The run this audit event pertains to (FK to execution.RunHistory, NOT NULL).</summary>
    public Guid RunId { get; set; }

    /// <summary>The target type of the scope this event pertains to.</summary>
    public string TargetType { get; set; } = string.Empty;

    /// <summary>The scope name this event pertains to.</summary>
    public string ScopeName { get; set; } = string.Empty;

    /// <summary>"Allow" or "Deny" (FK to ref.CredentialDecisionCodes).</summary>
    public string Decision { get; set; } = string.Empty;

    /// <summary>Human-readable reason, nullable.</summary>
    public string? Reason { get; set; }

    /// <summary>When the underlying secret was issued - set only on an issuance row.</summary>
    public DateTime? IssuedAt { get; set; }

    /// <summary>When the underlying secret is due to expire - set only on an issuance row.</summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>When this credential was explicitly revoked - set only on a revocation row.</summary>
    public DateTime? RevokedAt { get; set; }
}
