// File: UnreachableCredentialBrokerClient.cs
// The ICredentialBrokerClient of a host that must NEVER call the Credential Broker (build-vault-secrets). The Platform API composes the Assets
// service but, by the network rule, has no route to the Broker: leases are run-scoped and belong to the execution plane. This client holds no
// HttpClient and no base address; any call fails closed with the same typed denial an unreachable Broker would produce.

namespace AgentPlatform.AssetsService.Infrastructure.ExternalServices;

using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Application.Models;
using AgentPlatform.AssetsService.Domain.Exceptions;

/// <summary>A broker client that always refuses: the host has no network path to the Credential Broker by design.</summary>
public sealed class UnreachableCredentialBrokerClient : ICredentialBrokerClient
{
    /// <summary>Always refuses.</summary>
    /// <param name="request">The lease request (ignored).</param>
    /// <param name="ct">Cancellation (ignored).</param>
    /// <returns>Never returns.</returns>
    /// <exception cref="CredentialCheckoutDeniedException">Always: this host never calls the Credential Broker.</exception>
    public Task<CredentialLease> RequestAsync(CredentialLeaseRequest request, CancellationToken ct) =>
        throw new CredentialCheckoutDeniedException("this host has no route to the Credential Broker (leases are run-scoped and belong to the execution plane).");
}
