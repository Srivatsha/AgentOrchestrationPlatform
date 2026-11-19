// File: Audit.cs
// The optional audit port of the secrets seam. Secrets.Application does not depend on the shared audit component: it exposes ISecretAuditSink, and a host's
// composition adapts the sink to the platform audit writer (AgentPlatform.Audit.SecretsAdapter). With no sink registered (every Secrets test, and a host
// that does not audit) nothing is recorded and nothing changes.
//
// What is reported, deliberately little: the FIRST read of a secret by this process, a read that observed a NEW VERSION of a secret, and the outcome of a
// key-set refresh (accepted, or refused with the fixed reason code). A read served from the cache is NOT reported: that would be one row per use. The event
// carries the logical secret NAME only: never the value, never a vault path, never a key id, never a version label.

namespace AgentPlatform.Secrets.Application;

/// <summary>What happened to a secret.</summary>
public enum SecretAuditKind
{
    /// <summary>This process read the secret from the vault for the first time.</summary>
    FirstRead = 0,

    /// <summary>A refresh observed a different version of the secret.</summary>
    VersionChanged = 1,

    /// <summary>A refreshed key set passed the change policy and is now in use.</summary>
    RefreshAccepted = 2,

    /// <summary>A refreshed key set was refused; the last good set stays in use.</summary>
    RefreshRefused = 3,
}

/// <summary>One secret audit event.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="SecretName">The logical secret name (for example "service-auth/runner-public-key").</param>
/// <param name="ReasonCode">The fixed refusal reason for <see cref="SecretAuditKind.RefreshRefused"/>; null otherwise.</param>
public sealed record SecretAuditEvent(SecretAuditKind Kind, string SecretName, string? ReasonCode = null);

/// <summary>Receives secret audit events. Implementations must not block and must not throw.</summary>
public interface ISecretAuditSink
{
    /// <summary>Records one event.</summary>
    /// <param name="auditEvent">The event.</param>
    void Record(SecretAuditEvent auditEvent);
}
