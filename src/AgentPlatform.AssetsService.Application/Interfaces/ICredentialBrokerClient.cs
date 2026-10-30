// File: ICredentialBrokerClient.cs
// This chunk's own port onto the real, separately-deployed Credential Broker service - exactly the
// pattern component-technical-specification.md §17's 2026-10-02 correction names: "This service
// depends on ICredentialBroker the same way Agent Runtime does: its own ICredentialBrokerClient +
// local mirror types over HTTP (never a direct in-process reference to the Broker's assembly, per
// §11's 'never co-located' deployment rule)." Mirrored field-for-field from
// AgentPlatform.AgentRuntime.Application.Interfaces.ICredentialBrokerClient.cs per this chunk's own
// brief - no ProjectReference is ever taken on any AgentPlatform.CredentialBroker.* assembly; the
// concrete implementation (HttpCredentialBrokerClient, Infrastructure/ExternalServices) talks to
// the real, already-built AgentPlatform.CredentialBroker.Api's POST /credentials endpoint only.
//
// RevokeAsync is deliberately NOT part of this chunk's own surface: GetCredentialAsync "returns
// its CredentialLease unchanged" (this chunk's own Deliverables) to the caller, who - like Agent
// Runtime's own session lifecycle - owns the lease once issued. This service adds no revocation
// call of its own: it never opens a session with the credential, so it has no session-close event
// to key a revoke off of; the Broker's own backend TTL is the documented backstop
// (component-technical-specification.md §11), exactly as it is for every other caller.

namespace AgentPlatform.AssetsService.Application.Interfaces;

using AgentPlatform.AssetsService.Application.Models;

/// <summary>
/// This component's port onto the real, separately-deployed Credential Broker service. The only
/// way <see cref="IAssetReader.GetCredentialAsync"/> ever obtains a credential.
/// </summary>
public interface ICredentialBrokerClient
{
    /// <summary>
    /// Requests a short-lived credential lease for the given run and scope.
    /// </summary>
    /// <param name="request">The run and scope being requested.</param>
    /// <param name="ct">Cancellation token for the outbound call.</param>
    /// <returns>The issued lease, returned to <see cref="IAssetReader.GetCredentialAsync"/>'s own caller unchanged.</returns>
    /// <exception cref="Domain.Exceptions.CredentialCheckoutDeniedException">
    /// Thrown when the Broker denies the request (policy Deny) - this service must never fabricate
    /// a lease in this case, regardless of how many times the caller retries.
    /// </exception>
    Task<CredentialLease> RequestAsync(CredentialLeaseRequest request, CancellationToken ct);
}
