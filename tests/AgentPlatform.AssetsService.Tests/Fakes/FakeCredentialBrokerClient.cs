// File: FakeCredentialBrokerClient.cs
// In-memory ICredentialBrokerClient test double - used only by pure unit tests proving
// AssetReaderService.GetCredentialAsync builds the right CredentialLeaseRequest and returns the
// Broker's lease unchanged. The Definition of Done's own real-Broker-process requirement is
// satisfied separately by Integration/CredentialBrokerIntegrationTests.cs, which uses the real,
// non-fake HttpCredentialBrokerClient against an actually-running Broker process - never this
// fake.

namespace AgentPlatform.AssetsService.Tests.Fakes;

using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Application.Models;
using AgentPlatform.AssetsService.Domain.Exceptions;

public sealed class FakeCredentialBrokerClient : ICredentialBrokerClient
{
    public CredentialLeaseRequest? LastRequest { get; private set; }

    public CredentialLease? NextLease { get; set; }

    public bool Deny { get; set; }

    public Task<CredentialLease> RequestAsync(CredentialLeaseRequest request, CancellationToken ct)
    {
        LastRequest = request;

        if (Deny)
        {
            throw new CredentialCheckoutDeniedException("fake denial for test");
        }

        return Task.FromResult(NextLease ?? throw new InvalidOperationException("NextLease was not configured."));
    }
}
