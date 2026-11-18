// File: IAuditLogger.cs
// The SRP split component-technical-specification.md §11 names explicitly: "IPolicyEvaluator
// (is this allowed) is separate from ISecretBackend (talks to Vault/CyberArk) is separate from
// IAuditLogger (immutable record of every issuance)." CredentialBrokerService calls this
// before returning or throwing to the caller in every code path - see its own file header for
// why that ordering is load-bearing, not incidental.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Application.Models;

/// <summary>Writes one immutable row to the real, insert-only <c>security.CredentialAuditLog</c> table.</summary>
public interface IAuditLogger
{
    /// <summary>
    /// Records one audit event. Must complete (or throw) before the caller of
    /// <c>ICredentialBroker</c> receives its response - a crash between issuing/denying and
    /// writing this row is exactly the "unaudited action" the audit-before-response rule exists
    /// to prevent, so this call is always awaited before <c>RequestAsync</c>/<c>RevokeAsync</c>
    /// return control to their own caller.
    /// </summary>
    /// <param name="entry">The row to insert - see <see cref="CredentialAuditEntry"/>'s header for why this is always an INSERT, never an UPDATE.</param>
    Task RecordAsync(CredentialAuditEntry entry);
}
