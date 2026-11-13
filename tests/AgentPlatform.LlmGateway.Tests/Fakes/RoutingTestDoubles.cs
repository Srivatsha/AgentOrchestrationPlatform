// File: RoutingTestDoubles.cs
// Test doubles specific to DefaultModelRoutingPolicyTests - kept separate from
// FakePipelineCollaborators.cs since those model the LlmGatewayService-level pipeline ports,
// while these model the narrower routing-specific ports (ITenantRoutingTableProvider,
// ICircuitBreakerGate's IsOpen-only concern, ILlmProviderRegistry).

using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Application.Services;

namespace AgentPlatform.LlmGateway.Tests.Fakes;

/// <summary>A routing table provider returning a caller-supplied fixed chain regardless of tenant/hint.</summary>
public sealed class FixedRoutingTableProvider : ITenantRoutingTableProvider
{
    private readonly IReadOnlyList<RoutingTableEntry> _chain;

    /// <summary>Creates the fake over a fixed ordered chain.</summary>
    public FixedRoutingTableProvider(params RoutingTableEntry[] chain) => _chain = chain;

    /// <inheritdoc/>
    public Task<IReadOnlyList<RoutingTableEntry>> GetFallbackChainAsync(Guid tenantId, string complexityHint, CancellationToken ct = default) =>
        Task.FromResult(_chain);

    public Task<IReadOnlyList<RoutingTableEntry>?> GetAliasChainAsync(Guid tenantId, string modelAlias, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<RoutingTableEntry>?>(null);
}

/// <summary>A key resolver for tests whose providers need no key: any call is a test failure.</summary>
public sealed class ThrowingKeyResolver : IProviderKeyResolver
{
    public Task<AgentPlatform.LlmGateway.Application.Dtos.ResolvedProviderKey> ResolveAsync(Guid tenantId, Guid? projectId, string providerId, CancellationToken ct) =>
        throw new InvalidOperationException($"Key resolution was not expected for provider '{providerId}'.");
}

/// <summary>A circuit breaker gate whose open/closed state per provider id is set directly by the test - IsOpen only, ExecuteAsync is unused by routing-policy tests.</summary>
public sealed class ConfigurableCircuitBreakerGate : ICircuitBreakerGate
{
    private readonly HashSet<string> _openProviderIds = new();

    /// <summary>Marks a provider id as currently circuit-broken.</summary>
    public void MarkOpen(string providerId) => _openProviderIds.Add(providerId);

    /// <inheritdoc/>
    public bool IsOpen(string providerId) => _openProviderIds.Contains(providerId);

    /// <inheritdoc/>
    public Task<T> ExecuteAsync<T>(string providerId, Func<CancellationToken, Task<T>> action, CancellationToken ct) => action(ct);
}

/// <summary>A provider registry backed by a caller-supplied dictionary, so a test can model "routing table names a provider that was never registered."</summary>
public sealed class FixedProviderRegistry : ILlmProviderRegistry
{
    private readonly IReadOnlyDictionary<string, ILlmProviderClient> _clients;

    /// <summary>Creates the fake over the given provider clients, keyed by their own ProviderId.</summary>
    public FixedProviderRegistry(params ILlmProviderClient[] clients) => _clients = clients.ToDictionary(c => c.ProviderId, c => c);

    /// <inheritdoc/>
    public ILlmProviderClient? TryGet(string providerId) => _clients.TryGetValue(providerId, out var client) ? client : null;
}
