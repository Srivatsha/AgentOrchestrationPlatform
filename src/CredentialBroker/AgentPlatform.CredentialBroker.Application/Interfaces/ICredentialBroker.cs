// File: ICredentialBroker.cs
// Exact contract from component-technical-specification.md §11 - the one interface Agent
// Runtime (and every other caller) is meant to depend on; IPolicyEvaluator/ISecretBackend/
// IAuditLogger are this interface's own collaborators, never called directly by anything
// outside this component.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.Exceptions;

/// <summary>Public contract Agent Runtime calls - composes policy, backend, and audit.</summary>
public interface ICredentialBroker
{
    /// <summary>
    /// Requests a credential lease for the given run and scope.
    /// </summary>
    /// <param name="request">The run, scope, and optional requested TTL.</param>
    /// <returns>The issued lease, on Allow.</returns>
    /// <exception cref="CredentialDeniedException">Thrown on any Deny decision - the caller must not receive a lease in this case, regardless of how many times it retries.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Evaluate policy via IPolicyEvaluator; on Deny, write an audit
    ///    entry and throw CredentialDeniedException - never issue on a
    ///    Deny regardless of caller retries.
    /// 2. On Allow, issue via ISecretBackend with the shortest TTL that
    ///    covers the expected session duration.
    /// 3. Write an immutable IAuditLogger entry: RunId, TargetType,
    ///    Scope, IssuedAt, ExpiresAt - before returning to the caller.
    /// 4. Return the lease; the caller (Agent Runtime) is responsible
    ///    for calling RevokeAsync when the session closes.
    /// </remarks>
    Task<CredentialLease> RequestAsync(CredentialRequest request);

    /// <summary>
    /// Revokes a previously issued lease, deterministically closing it on session end.
    /// </summary>
    /// <param name="lease">The lease to revoke.</param>
    /// <remarks>
    /// Steps:
    /// 1. Ask the backend to revoke the underlying secret. A failure here is logged, not
    ///    swallowed silently, but does not throw past this method - the backend's own TTL is
    ///    the documented backstop for exactly this failure mode (defense in depth).
    /// 2. Write an immutable IAuditLogger entry recording the revocation attempt and its
    ///    outcome - before this method returns to the caller, same as RequestAsync.
    /// </remarks>
    Task RevokeAsync(CredentialLease lease);
}
