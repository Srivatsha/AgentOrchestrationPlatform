// File: InMemoryLlmProviderRegistry.cs
// The real ILlmProviderRegistry (see Application/Services/DefaultModelRoutingPolicy.cs, where the
// interface itself is declared) - a thin, process-lifetime lookup over whichever
// ILlmProviderClient instances were registered via AddLlmGateway's DI wiring. Kept in Infrastructure
// (not Application) purely because it is trivial composition-root plumbing, not use-case logic;
// the interface it implements deliberately lives in Application so DefaultModelRoutingPolicy never
// needs a ProjectReference to Infrastructure to depend on it.

using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Services;

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

/// <summary>
/// Looks up a registered <see cref="ILlmProviderClient"/> by its <see cref="ILlmProviderClient.ProviderId"/>.
/// </summary>
public sealed class InMemoryLlmProviderRegistry : ILlmProviderRegistry
{
    private readonly IReadOnlyDictionary<string, ILlmProviderClient> _clientsByProviderId;

    /// <summary>Creates the registry over every <see cref="ILlmProviderClient"/> registered in DI.</summary>
    /// <param name="clients">Every registered provider client - duplicate provider ids are rejected, since routing tables must resolve unambiguously.</param>
    /// <exception cref="ArgumentException">Thrown when two clients share the same <see cref="ILlmProviderClient.ProviderId"/>.</exception>
    public InMemoryLlmProviderRegistry(IEnumerable<ILlmProviderClient> clients)
    {
        _clientsByProviderId = clients.ToDictionary(c => c.ProviderId, c => c);
    }

    /// <inheritdoc/>
    public ILlmProviderClient? TryGet(string providerId) =>
        _clientsByProviderId.TryGetValue(providerId, out var client) ? client : null;
}
