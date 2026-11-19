// File: ICredentialBroker.cs
// Exact contract from component-technical-specification.md §11 - the one interface Agent
// Runtime (and every other caller) is meant to depend on; IPolicyEvaluator/ISecretBackend/
// IAuditLogger are this interface's own collaborators, never called directly by anything
// outside this component.
//
// build-connector-credentials: two deliberate changes to the §11 text, both required by the owner's decisions of 2026-11-18.
//   * RequestAsync's request carries the authenticated Caller (client id and token tenant), and the lease it returns carries the issued secret value
//     once. A lease record is persisted before the lease is returned.
//   * RevokeAsync takes a RevokeRequest (the lease id and the authenticated caller) instead of a CredentialLease rebuilt from the request body: the
//     Broker loads its own persisted record, so a forged scope, backend lease id or time can never reach the vault.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.Exceptions;

/// <summary>Public contract Agent Runtime calls - composes policy, backend, lease record and audit.</summary>
public interface ICredentialBroker
{
    /// <summary>
    /// Requests a credential lease for the given run and scope.
    /// </summary>
    /// <param name="request">The run, scope, authenticated caller, and optional requested TTL.</param>
    /// <returns>The issued lease (carrying its secret once), on Allow.</returns>
    /// <exception cref="CredentialDeniedException">Thrown on any Deny decision - the caller must not receive a lease in this case, regardless of how many times it retries.</exception>
    /// <exception cref="CredentialIssuanceFailedException">Policy allowed the request but nothing was issued (backend, lease record or audit failure); any backend lease obtained was revoked.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Evaluate policy via IPolicyEvaluator (including that the caller's tenant is the run's tenant); on Deny, write an audit
    ///    entry and throw CredentialDeniedException - never issue on a
    ///    Deny regardless of caller retries.
    /// 2. On Allow, issue via ISecretBackend for (tenant, scope) with the shortest TTL that
    ///    covers the expected session duration; clamp the lease to the Broker's maximum.
    /// 3. Persist the lease record. If that write fails, revoke the backend lease and issue nothing.
    /// 4. Write an immutable IAuditLogger entry: RunId, TargetType,
    ///    Scope, IssuedAt, ExpiresAt - before returning to the caller. If that write fails, revoke the lease and issue nothing.
    /// 5. Return the lease; the caller (Agent Runtime) is responsible
    ///    for calling RevokeAsync when the session closes (the reaper revokes it after expiry if not).
    /// </remarks>
    Task<CredentialLease> RequestAsync(CredentialRequest request);

    /// <summary>
    /// Revokes a previously issued lease by its id, deterministically closing it on session end.
    /// </summary>
    /// <param name="request">The lease id and the authenticated caller.</param>
    /// <returns><see cref="RevokeOutcome.Revoked"/> (also for an already-revoked lease), or <see cref="RevokeOutcome.NotFound"/> for an unknown lease or one that is not this caller's.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Load the lease record. Unknown, another tenant's, or issued to another client: NotFound (the foreign attempt is audited against the lease's run).
    /// 2. An already-revoked record is a no-op success.
    /// 3. Ask the backend to revoke the underlying secret. A failure here is logged, not
    ///    swallowed silently, but does not throw past this method - the backend's own TTL and the reaper are
    ///    the documented backstops for exactly this failure mode (defense in depth). The record stays outstanding in that case.
    /// 4. Mark the record revoked, then write an immutable IAuditLogger entry recording the revocation attempt and its
    ///    outcome - before this method returns to the caller, same as RequestAsync.
    /// </remarks>
    Task<RevokeOutcome> RevokeAsync(RevokeRequest request);
}
