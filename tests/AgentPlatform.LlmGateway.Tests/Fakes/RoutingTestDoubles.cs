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
    /// <summary>Always throws: a provider that needs no key must never trigger key resolution.</summary>
    public Task<AgentPlatform.LlmGateway.Application.Dtos.ResolvedProviderKey> ResolveAsync(Guid tenantId, Guid? projectId, string providerId, bool requireProjectKeys, CancellationToken ct) =>
        throw new InvalidOperationException($"Key resolution was not expected for provider '{providerId}'.");
}

/// <summary>A tenant settings store returning a fixed "require project keys" value (or throwing, to model a failed read).</summary>
public sealed class FixedSettingsStore : ITenantLlmSettingsStore
{
    private readonly bool _requireProjectKeys;
    private readonly bool _throws;

    /// <summary>Creates the fake.</summary>
    /// <param name="requireProjectKeys">The switch value every tenant reads.</param>
    /// <param name="throws">When true, a read throws instead.</param>
    public FixedSettingsStore(bool requireProjectKeys, bool throws = false)
    {
        _requireProjectKeys = requireProjectKeys;
        _throws = throws;
    }

    /// <summary>How many times the switch was read.</summary>
    public int Reads { get; private set; }

    /// <inheritdoc/>
    public Task<bool> GetRequireProjectKeysAsync(Guid tenantId, CancellationToken ct)
    {
        Reads++;
        return _throws ? throw new InvalidOperationException("settings unavailable") : Task.FromResult(_requireProjectKeys);
    }

    /// <inheritdoc/>
    public Task SetRequireProjectKeysAsync(Guid tenantId, bool requireProjectKeys, Guid actorUserId, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>A key resolver that serves a key for chosen providers and refuses the rest with ProviderKeyMissing.</summary>
public sealed class ScriptedKeyResolver : IProviderKeyResolver
{
    private readonly HashSet<string> _withKey;
    private readonly Exception? _failWith;

    /// <summary>Creates the fake.</summary>
    /// <param name="providersWithKey">Providers for which a key exists.</param>
    /// <param name="failWith">When set, every resolution throws this instead.</param>
    public ScriptedKeyResolver(IEnumerable<string> providersWithKey, Exception? failWith = null)
    {
        _withKey = providersWithKey.ToHashSet();
        _failWith = failWith;
    }

    /// <inheritdoc/>
    public Task<AgentPlatform.LlmGateway.Application.Dtos.ResolvedProviderKey> ResolveAsync(Guid tenantId, Guid? projectId, string providerId, bool requireProjectKeys, CancellationToken ct)
    {
        if (_failWith is not null)
        {
            throw _failWith;
        }

        if (!_withKey.Contains(providerId))
        {
            throw new AgentPlatform.LlmGateway.Domain.Exceptions.ProviderKeyMissingException(providerId, projectKeyRequired: true);
        }

        return Task.FromResult(new AgentPlatform.LlmGateway.Application.Dtos.ResolvedProviderKey(
            new AgentPlatform.LlmGateway.Application.Dtos.ProviderCredential(Guid.NewGuid(), "sk-test-scripted-0123456789ABCDEF"),
            AgentPlatform.LlmGateway.Domain.Enums.ProviderKeyScopeKind.Project));
    }
}

/// <summary>A provider client that needs an API key and records whether it was ever invoked.</summary>
public sealed class KeyedStubProviderClient : ILlmProviderClient
{
    /// <summary>Creates the stub.</summary>
    /// <param name="providerId">The provider id.</param>
    public KeyedStubProviderClient(string providerId) => ProviderId = providerId;

    /// <inheritdoc/>
    public string ProviderId { get; }

    /// <inheritdoc/>
    public bool RequiresApiKey => true;

    /// <summary>True once CompleteAsync was called.</summary>
    public bool Invoked { get; private set; }

    /// <inheritdoc/>
    public Task<AgentPlatform.LlmGateway.Application.Dtos.LlmResponse> CompleteAsync(AgentPlatform.LlmGateway.Application.Dtos.LlmRequest request, CancellationToken ct)
    {
        Invoked = true;
        throw new InvalidOperationException("The stub is never called by routing tests.");
    }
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
