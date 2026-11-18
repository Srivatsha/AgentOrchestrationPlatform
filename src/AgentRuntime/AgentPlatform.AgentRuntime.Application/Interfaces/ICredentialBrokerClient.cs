// File: ICredentialBrokerClient.cs
// Exactly the abstraction component-technical-specification.md §6's SOLID/DIP text names:
// "Runtime depends on ICredentialBrokerClient, never on the Vault SDK directly; swapping
// CyberArk for HashiCorp changes only the Broker's internals." Agent Runtime is a separate
// deployable from build-credential-broker's own Api (per the blueprint's network-isolation
// placement decision), so this is not a same-process interface reference - it is this
// component's own Application-layer port, implemented in Infrastructure by a real HTTP client
// calling the real, already-built AgentPlatform.CredentialBroker.Api's
// POST /credentials / POST /credentials/revoke endpoints. Never call the Vault/CyberArk SDK, or
// any secrets backend, directly from this component - see this chunk's own Do-not list.

namespace AgentPlatform.AgentRuntime.Application.Interfaces;

using AgentPlatform.AgentRuntime.Application.Models;

/// <summary>
/// This component's port onto the real, separately-deployed Credential Broker service. The
/// only way any code in Agent Runtime obtains or gives up a credential.
/// </summary>
public interface ICredentialBrokerClient
{
    /// <summary>
    /// Requests a short-lived credential lease for the given run and scope.
    /// </summary>
    /// <param name="request">The run, scope, and optional requested TTL.</param>
    /// <param name="ct">Cancellation token for the outbound call.</param>
    /// <returns>The issued lease.</returns>
    /// <exception cref="Domain.Exceptions.CredentialCheckoutDeniedException">
    /// Thrown when the Broker denies the request (policy Deny) - Agent Runtime must never open
    /// a connection in this case, regardless of how many times the caller retries.
    /// </exception>
    Task<CredentialLease> RequestAsync(CredentialLeaseRequest request, CancellationToken ct);

    /// <summary>
    /// Revokes a previously issued lease, deterministically, on session close.
    /// </summary>
    /// <param name="lease">The lease to revoke.</param>
    /// <param name="ct">Cancellation token for the outbound call.</param>
    /// <remarks>
    /// A failure here (the Broker being unreachable, or itself failing to revoke against its
    /// backend) is defense-in-depth territory: the Broker's own backend TTL is the documented
    /// backstop, exactly as component-technical-specification.md §11 specifies for the Broker
    /// itself. Implementations should log a failure here, not let it prevent the rest of
    /// ISessionProvider.CloseAsync's own cleanup (connection close, capacity release) from
    /// completing.
    /// </remarks>
    Task RevokeAsync(CredentialLease lease, CancellationToken ct);
}
