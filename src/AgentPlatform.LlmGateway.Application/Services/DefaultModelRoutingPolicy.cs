// File: DefaultModelRoutingPolicy.cs
// The real IModelRoutingPolicy implementation, sitting in Application/Services per the Project
// structure convention ("use-case orchestration - depends on Domain + its own Interfaces/ only,
// never a concrete Infrastructure type"): both of its dependencies (ITenantRoutingTableProvider,
// ICircuitBreakerGate, ILlmProviderRegistry) are Application-level ports: whatever concrete
// config source or Polly wiring backs them lives in Infrastructure, never referenced here.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Domain.Exceptions;

using Microsoft.Extensions.Logging;

namespace AgentPlatform.LlmGateway.Application.Services;

/// <summary>
/// Provider registry lookup, kept as its own tiny port so <see cref="DefaultModelRoutingPolicy"/>
/// depends on an interface rather than a concrete collection type - registered clients are
/// supplied via DI at Infrastructure's composition-root extension.
/// </summary>
public interface ILlmProviderRegistry
{
    /// <summary>Looks up a registered provider client by id.</summary>
    /// <param name="providerId">The provider id to look up.</param>
    /// <returns>The matching client, or <see langword="null"/> if none is registered under that id.</returns>
    ILlmProviderClient? TryGet(string providerId);
}

/// <summary>
/// Resolves a route by reading the calling tenant's configured fallback chain and skipping any
/// provider whose circuit is currently open.
/// </summary>
public sealed class DefaultModelRoutingPolicy : IModelRoutingPolicy
{
    private readonly ITenantRoutingTableProvider _routingTableProvider;
    private readonly ICircuitBreakerGate _circuitBreakerGate;
    private readonly ILlmProviderRegistry _providerRegistry;
    private readonly IProviderKeyResolver _keyResolver;
    private readonly ILogger<DefaultModelRoutingPolicy> _logger;

    /// <summary>Creates the policy over its four collaborators.</summary>
    /// <param name="routingTableProvider">Supplies each tenant's ordered fallback chain.</param>
    /// <param name="circuitBreakerGate">Reports whether a given provider is currently circuit-broken.</param>
    /// <param name="providerRegistry">Resolves a provider id to its registered client instance.</param>
    /// <param name="keyResolver">Resolves the per-call provider API key for each candidate that needs one.</param>
    /// <param name="logger">Logs fallback decisions.</param>
    public DefaultModelRoutingPolicy(
        ITenantRoutingTableProvider routingTableProvider,
        ICircuitBreakerGate circuitBreakerGate,
        ILlmProviderRegistry providerRegistry,
        IProviderKeyResolver keyResolver,
        ILogger<DefaultModelRoutingPolicy> logger)
    {
        _routingTableProvider = routingTableProvider;
        _circuitBreakerGate = circuitBreakerGate;
        _providerRegistry = providerRegistry;
        _keyResolver = keyResolver;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read the calling node's declared complexity hint (e.g.
    ///    "classification" vs "deep-reasoning") from LlmRequest.Metadata.
    /// 2. Look up the tenant's configured routing table for that hint -
    ///    tenants may pin specific models for cost or compliance reasons.
    /// 3. If the preferred provider is circuit-broken (see reliability
    ///    notes), fall back to the next configured provider in order.
    /// 3b. For a candidate whose client needs an API key, resolve the key for this call's tenant and project
    ///    (project key, then tenant default unless the tenant requires project keys). A missing key makes
    ///    that candidate unavailable and falls through to the next one, exactly like an open circuit; the
    ///    call is refused with ProviderKeyMissing only when no candidate is usable and at least one was
    ///    skipped for its key. Exception: when the skip was caused by the tenant's "require project keys"
    ///    setting, a later key-free candidate (the fake provider) is NOT used; the call is refused with
    ///    ProviderKeyMissing. A later provider for which the project has its own key is still allowed.
    /// 4. Return the resolved ILlmProviderClient plus the resolved model
    ///    identifier, the chosen chain entry (for prices) and the resolved key to use.
    /// </remarks>
    public async Task<ResolvedRoute> ResolveAsync(LlmRequest request)
    {
        IReadOnlyList<RoutingTableEntry> fallbackChain;
        try
        {
            if (!string.IsNullOrWhiteSpace(request.ModelAlias))
            {
                // An alias is a logical name; an unknown one is refused (deny by default), never guessed at
                // and never passed through as a real model id.
                fallbackChain = await _routingTableProvider.GetAliasChainAsync(request.TenantId, request.ModelAlias).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"Model alias '{request.ModelAlias}' is not configured for tenant {request.TenantId}.");
            }
            else
            {
                fallbackChain = await _routingTableProvider.GetFallbackChainAsync(request.TenantId, request.ComplexityHint).ConfigureAwait(false);
            }
        }
        catch (InvalidOperationException ex)
        {
            // A deny-by-default routing-table rejection (a tenant with a declared override table
            // and no entry for this hint - see ConfigurationTenantRoutingTableProvider's own header)
            // is, from this caller's perspective, indistinguishable from "no provider is available
            // for this request" - normalized into the same exception LlmGatewayService already
            // handles gracefully, rather than letting a raw InvalidOperationException escape.
            _logger.LogWarning(ex, "Routing table resolution denied for tenant {TenantId}, hint '{ComplexityHint}': {Message}", request.TenantId, request.ComplexityHint, ex.Message);
            throw new NoAvailableLlmProviderException(Array.Empty<string>());
        }

        var attempted = new List<string>(fallbackChain.Count);
        ProviderKeyMissingException? firstMissingKey = null;

        foreach (var candidate in fallbackChain)
        {
            attempted.Add(candidate.ProviderId);

            if (_circuitBreakerGate.IsOpen(candidate.ProviderId))
            {
                _logger.LogWarning(
                    "LLM provider {ProviderId} is circuit-broken; falling back to the next configured candidate for tenant {TenantId}.",
                    candidate.ProviderId, request.TenantId);
                continue;
            }

            var client = _providerRegistry.TryGet(candidate.ProviderId);
            if (client is null)
            {
                _logger.LogWarning(
                    "Routing table names provider {ProviderId} but no ILlmProviderClient is registered under that id; skipping.",
                    candidate.ProviderId);
                continue;
            }

            // Under "require project keys", a candidate skipped for a missing key must not be replaced by a
            // key-free provider (the fake): refuse with the ProviderKeyMissing category. Another provider
            // for which the project has its own key remains allowed (handled below by resolving its key).
            if (!client.RequiresApiKey && firstMissingKey is { ProjectKeyRequired: true })
            {
                _logger.LogWarning(
                    "Refusing key-free provider {ProviderId} for tenant {TenantId}: a chain entry was skipped for a missing project key and the tenant requires project keys.",
                    candidate.ProviderId, request.TenantId);
                throw firstMissingKey;
            }

            ResolvedProviderKey? key = null;
            if (client.RequiresApiKey)
            {
                try
                {
                    // The tenant and project are the platform-derived ones on the request, never client values.
                    key = await _keyResolver.ResolveAsync(request.TenantId, request.ProjectId, candidate.ProviderId, CancellationToken.None).ConfigureAwait(false);
                }
                catch (ProviderKeyMissingException missing)
                {
                    firstMissingKey ??= missing;
                    _logger.LogWarning(
                        "No provider key for {ProviderId} (tenant {TenantId}, project {ProjectId}); falling back to the next configured candidate.",
                        candidate.ProviderId, request.TenantId, request.ProjectId);
                    continue;
                }
            }

            return new ResolvedRoute(client, candidate.ModelId, key, candidate);
        }

        if (firstMissingKey is not null)
        {
            throw firstMissingKey;
        }

        throw new NoAvailableLlmProviderException(attempted);
    }
}
