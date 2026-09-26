// File: InMemoryProviderKeySecretStore.cs
// A real, functional IProviderKeySecretStore for local development and tests - not a mock. Per
// this repository's established environment-reality pattern (e.g. InMemorySecretBackend in
// build-credential-broker), this is what every end-to-end Gateway test in this component's test
// project actually runs against, since no real Vault server is reachable from this environment.
// Never used with a real, production-value API key in a running system - see the Do-not list note
// on never sourcing real keys from appsettings/environment variables; this class exists precisely
// so tests never need to.

using AgentPlatform.LlmGateway.Application.Interfaces;

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

/// <summary>
/// A real, in-memory <see cref="IProviderKeySecretStore"/> seeded at construction time. Intended
/// for local development and tests standing in for a real Vault/Credential Broker deployment.
/// </summary>
public sealed class InMemoryProviderKeySecretStore : IProviderKeySecretStore
{
    private readonly IReadOnlyDictionary<string, string> _keysByProviderId;

    /// <summary>Creates the store, seeded with the given provider-id-to-key map.</summary>
    /// <param name="keysByProviderId">The fixed set of provider keys this store serves.</param>
    public InMemoryProviderKeySecretStore(IReadOnlyDictionary<string, string> keysByProviderId)
    {
        _keysByProviderId = keysByProviderId;
    }

    /// <inheritdoc/>
    public Task<string> GetApiKeyAsync(string providerId, CancellationToken ct)
    {
        if (!_keysByProviderId.TryGetValue(providerId, out var key))
        {
            throw new KeyNotFoundException($"No API key configured for provider '{providerId}'.");
        }

        return Task.FromResult(key);
    }
}
