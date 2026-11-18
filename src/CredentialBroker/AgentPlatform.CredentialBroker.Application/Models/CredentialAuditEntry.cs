// File: CredentialAuditEntry.cs
// The shape IAuditLogger.RecordAsync writes into the real, insert-only security.CredentialAuditLog
// table. IMPORTANT data-integrity note (the reason this type has three named factory methods
// instead of a public constructor): CredentialAuditLog has UPDATE and DELETE denied to the
// application database role at the SQL Server level (see data-model-specification.md §6 and
// the real DENY grants build-data-model-migrations applied) - so a later event about an
// already-issued lease (its revocation) can never be recorded by updating that lease's
// original row. It is recorded as a SEPARATE, newly inserted row that references the same
// RunId/Scope. Each of the three factories below therefore produces a self-consistent row
// for exactly one audit event; nothing in this component ever mutates a row after it's written.

namespace AgentPlatform.CredentialBroker.Application.Models;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>One immutable row to be inserted into <c>security.CredentialAuditLog</c>.</summary>
public sealed record CredentialAuditEntry
{
    /// <summary>The run this audit event pertains to.</summary>
    public RunId RunId { get; }

    /// <summary>The target type of the scope this event pertains to.</summary>
    public string TargetType { get; }

    /// <summary>The scope name this event pertains to.</summary>
    public string ScopeName { get; }

    /// <summary>"Allow" or "Deny" - the two values of <c>ref.CredentialDecisionCodes</c>.</summary>
    public string Decision { get; }

    /// <summary>Human-readable reason, populated for every row (deny reasons, or an issuance/revocation note).</summary>
    public string? Reason { get; }

    /// <summary>When the underlying secret was issued - set only on an issuance row.</summary>
    public DateTimeOffset? IssuedAt { get; }

    /// <summary>When the underlying secret is due to expire - set only on an issuance row.</summary>
    public DateTimeOffset? ExpiresAt { get; }

    /// <summary>When this credential was explicitly revoked - set only on a revocation row.</summary>
    public DateTimeOffset? RevokedAt { get; }

    /// <summary>Assigns every field directly - only reachable through the three named factory methods below, never called with an inconsistent combination of fields.</summary>
    /// <param name="runId">The run this event pertains to.</param>
    /// <param name="targetType">The scope's target type.</param>
    /// <param name="scopeName">The scope's name.</param>
    /// <param name="decision">"Allow" or "Deny".</param>
    /// <param name="reason">Human-readable explanation.</param>
    /// <param name="issuedAt">Set only for an issuance row.</param>
    /// <param name="expiresAt">Set only for an issuance row.</param>
    /// <param name="revokedAt">Set only for a revocation row.</param>
    private CredentialAuditEntry(
        RunId runId, string targetType, string scopeName, string decision,
        string? reason, DateTimeOffset? issuedAt, DateTimeOffset? expiresAt, DateTimeOffset? revokedAt)
    {
        RunId = runId;
        TargetType = targetType;
        ScopeName = scopeName;
        Decision = decision;
        Reason = reason;
        IssuedAt = issuedAt;
        ExpiresAt = expiresAt;
        RevokedAt = revokedAt;
    }

    /// <summary>Builds the row recorded the moment a credential is issued (Decision = "Allow").</summary>
    /// <param name="runId">The run the credential was issued for.</param>
    /// <param name="scope">The scope that was issued.</param>
    /// <param name="reasonText">Why policy allowed this request.</param>
    /// <param name="issuedAt">When the backend issued the secret.</param>
    /// <param name="expiresAt">When the backend will auto-expire it.</param>
    public static CredentialAuditEntry ForIssuance(RunId runId, CredentialScope scope, string reasonText, DateTimeOffset issuedAt, DateTimeOffset expiresAt) =>
        new(runId, scope.TargetType, scope.ScopeName, "Allow", reasonText, issuedAt, expiresAt, revokedAt: null);

    /// <summary>Builds the row recorded the moment a request is denied (Decision = "Deny").</summary>
    /// <param name="runId">The run that made the request.</param>
    /// <param name="scope">The scope that was requested.</param>
    /// <param name="reasonText">Why policy denied this request.</param>
    public static CredentialAuditEntry ForDenial(RunId runId, CredentialScope scope, string reasonText) =>
        new(runId, scope.TargetType, scope.ScopeName, "Deny", reasonText, issuedAt: null, expiresAt: null, revokedAt: null);

    /// <summary>
    /// Builds the SEPARATE row recorded when a previously issued credential is explicitly
    /// revoked - never an update of the original issuance row (see this file's header).
    /// </summary>
    /// <param name="runId">The run whose credential was revoked.</param>
    /// <param name="scope">The scope that was revoked.</param>
    /// <param name="revokedAt">When the revocation happened.</param>
    /// <param name="reasonText">Whether the backend call succeeded, for operators reading the log.</param>
    public static CredentialAuditEntry ForRevocation(RunId runId, CredentialScope scope, DateTimeOffset revokedAt, string reasonText) =>
        new(runId, scope.TargetType, scope.ScopeName, "Allow", reasonText, issuedAt: null, expiresAt: null, revokedAt: revokedAt);
}
