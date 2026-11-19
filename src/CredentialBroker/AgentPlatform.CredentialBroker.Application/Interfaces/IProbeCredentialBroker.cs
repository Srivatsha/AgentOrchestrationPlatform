// File: IProbeCredentialBroker.cs
// The run-less probe lease contract (build-connector-credentials part 3). Kept apart from ICredentialBroker so the run-bound contract of spec section 11 is
// not relaxed: a probe lease has its own route, its own permission (svc.credentials.probe), its own TTL ceiling and its own cap. Revoking a probe lease uses
// the same ICredentialBroker.RevokeAsync (by lease id; tenant and client are checked as for any lease).

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.Exceptions;

/// <summary>Issues the short-lived credential lease of one claimed connection test.</summary>
public interface IProbeCredentialBroker
{
    /// <summary>Requests the probe lease of a claimed connection test.</summary>
    /// <param name="request">The test id and the authenticated caller.</param>
    /// <returns>The issued lease (carrying its secret once).</returns>
    /// <exception cref="CredentialDeniedException">Policy denied (unknown, foreign or unclaimed test: ProbeNotAvailable; an unrevoked lease exists; a cap or quota is reached).</exception>
    /// <exception cref="CredentialIssuanceFailedException">Nothing was issued (backend, record or audit failure); any backend lease obtained was revoked.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Read the test row. It must exist, belong to the caller's token tenant, be Running, be on a Draft or Active revision and have a credential scope;
    ///    otherwise ProbeNotAvailable (one answer for all of those).
    /// 2. Deny while an unrevoked probe lease exists for the test; deny past the per-tenant hourly probe cap and the tenant's hourly lease quota.
    /// 3. Issue from the backend for (token tenant, scope from the row) with the fixed probe TTL.
    /// 4. Persist the lease record, then write the REQUIRED platform audit record broker.probe.granted. A failure of either revokes the backend lease and issues nothing.
    /// </remarks>
    Task<CredentialLease> RequestProbeAsync(ProbeRequest request);
}
