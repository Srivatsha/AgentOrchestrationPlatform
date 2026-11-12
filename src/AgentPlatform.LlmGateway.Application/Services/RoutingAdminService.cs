// File: RoutingAdminService.cs
// Admin service for a tenant's routing table. It validates a submitted chain (known provider ids,
// non-empty model ids, non-negative prices, at least one enabled entry), persists it through
// IRoutingRouteStore, and clears the routing cache so the next call in this process uses the change.
// Switching the model behind an alias such as "standard" is one ReplaceChainAsync call.

using System.Text.RegularExpressions;

using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Domain;
using AgentPlatform.LlmGateway.Domain.Exceptions;

using Microsoft.Extensions.Logging;

namespace AgentPlatform.LlmGateway.Application.Services;

/// <summary>The real <see cref="IRoutingAdminService"/>.</summary>
public sealed class RoutingAdminService : IRoutingAdminService
{
    /// <summary>The two route kinds stored in llm.Routes.</summary>
    public static readonly IReadOnlyList<string> RouteKinds = new[] { "Alias", "ComplexityHint" };

    private const int MaxChainLength = 10;
    private const decimal MaxPricePer1K = 1000m;
    private static readonly Regex RouteKeyPattern = new("^[A-Za-z0-9._-]{1,100}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IRoutingRouteStore _store;
    private readonly IRoutingTableCache _cache;
    private readonly ILogger<RoutingAdminService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Persists routes.</param>
    /// <param name="cache">Cleared after every change.</param>
    /// <param name="logger">Logs route changes.</param>
    public RoutingAdminService(IRoutingRouteStore store, IRoutingTableCache cache, ILogger<RoutingAdminService> logger)
    {
        _store = store;
        _cache = cache;
        _logger = logger;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<RouteDefinition>> ListAsync(Guid tenantId, CancellationToken ct) =>
        _store.ListAsync(tenantId, ct);

    /// <inheritdoc/>
    public Task<RouteDefinition> ReplaceChainAsync(Guid tenantId, string routeKind, string routeKey, IReadOnlyList<RouteChainEntryInput> chain, Guid actorUserId, CancellationToken ct) =>
        SaveAsync(tenantId, routeKind, routeKey, chain, actorUserId, RouteSaveMode.ReplaceExisting, ct);

    /// <inheritdoc/>
    public Task<RouteDefinition> CreateAsync(Guid tenantId, string routeKind, string routeKey, IReadOnlyList<RouteChainEntryInput> chain, Guid actorUserId, CancellationToken ct) =>
        SaveAsync(tenantId, routeKind, routeKey, chain, actorUserId, RouteSaveMode.CreateNew, ct);

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Validate the kind and key.
    /// 2. Delete the route (its chain goes with it).
    /// 3. Clear the tenant's routing cache and log the change.
    /// </remarks>
    public async Task<bool> DeleteAsync(Guid tenantId, string routeKind, string routeKey, Guid actorUserId, CancellationToken ct)
    {
        ValidateRouteName(routeKind, routeKey);
        var deleted = await _store.DeleteAsync(tenantId, routeKind, routeKey, ct).ConfigureAwait(false);
        _cache.Invalidate(tenantId);
        _logger.LogInformation(
            "Route deleted: tenant {TenantId}, {RouteKind} {RouteKey}, existed {Existed}, actor {ActorUserId}.",
            tenantId, routeKind, routeKey, deleted, actorUserId);
        return deleted;
    }

    /// <summary>Validates and persists a chain, then clears the cache.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Validate kind, key and every chain entry.
    /// 2. Persist (replace or create).
    /// 3. Clear the tenant's routing cache so the next call uses the new chain; log the change.
    /// </remarks>
    private async Task<RouteDefinition> SaveAsync(Guid tenantId, string routeKind, string routeKey, IReadOnlyList<RouteChainEntryInput> chain, Guid actorUserId, RouteSaveMode mode, CancellationToken ct)
    {
        ValidateRouteName(routeKind, routeKey);
        ValidateChain(chain);

        var saved = await _store.SaveAsync(tenantId, routeKind, routeKey, chain, actorUserId, mode, ct).ConfigureAwait(false);
        _cache.Invalidate(tenantId);
        _logger.LogInformation(
            "Route {Mode}: tenant {TenantId}, {RouteKind} {RouteKey}, entries {EntryCount}, actor {ActorUserId}.",
            mode, tenantId, routeKind, routeKey, chain.Count, actorUserId);
        return saved;
    }

    /// <summary>Validates a route kind and key.</summary>
    private static void ValidateRouteName(string routeKind, string routeKey)
    {
        if (!RouteKinds.Contains(routeKind))
        {
            throw new RoutingValidationException("routeKind must be 'Alias' or 'ComplexityHint'.");
        }

        if (string.IsNullOrEmpty(routeKey) || !RouteKeyPattern.IsMatch(routeKey))
        {
            throw new RoutingValidationException("routeKey must be 1 to 100 characters of letters, digits, '.', '_' or '-'.");
        }
    }

    /// <summary>Validates every entry of a chain.</summary>
    private static void ValidateChain(IReadOnlyList<RouteChainEntryInput> chain)
    {
        if (chain is null || chain.Count == 0)
        {
            throw new RoutingValidationException("The chain must contain at least one entry.");
        }

        if (chain.Count > MaxChainLength)
        {
            throw new RoutingValidationException($"The chain may contain at most {MaxChainLength} entries.");
        }

        for (var i = 0; i < chain.Count; i++)
        {
            var entry = chain[i];
            var position = i + 1;

            if (!LlmProviders.IsKnown(entry.ProviderId))
            {
                throw new RoutingValidationException($"Entry {position}: providerId is not a known provider ({string.Join(", ", LlmProviders.All)}).");
            }

            if (string.IsNullOrWhiteSpace(entry.ModelId) || entry.ModelId.Length > 200 || entry.ModelId.Any(char.IsControl))
            {
                throw new RoutingValidationException($"Entry {position}: modelId must be 1 to 200 characters with no control characters.");
            }

            if (entry.ContextWindowTokens is <= 0)
            {
                throw new RoutingValidationException($"Entry {position}: contextWindowTokens must be positive.");
            }

            if (entry.InputPricePer1KUsd is < 0 or > MaxPricePer1K || entry.OutputPricePer1KUsd is < 0 or > MaxPricePer1K)
            {
                throw new RoutingValidationException($"Entry {position}: prices must be between 0 and {MaxPricePer1K}.");
            }
        }

        if (!chain.Any(e => e.Enabled))
        {
            throw new RoutingValidationException("At least one chain entry must be enabled.");
        }
    }
}
