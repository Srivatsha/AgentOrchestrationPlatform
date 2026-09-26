// File: RoutingTableEntry.cs
// One candidate in a tenant's ordered fallback chain, as returned by ITenantRoutingTableProvider.

namespace AgentPlatform.LlmGateway.Application.Models;

/// <summary>
/// One (provider, model) candidate in a tenant's configured fallback chain for a complexity hint.
/// </summary>
/// <param name="ProviderId">The provider id to try (must match a registered <see cref="Interfaces.ILlmProviderClient.ProviderId"/>).</param>
/// <param name="ModelId">The specific model identifier to request from that provider.</param>
public sealed record RoutingTableEntry(string ProviderId, string ModelId);
