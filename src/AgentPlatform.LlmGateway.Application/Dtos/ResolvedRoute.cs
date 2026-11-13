// File: ResolvedRoute.cs
// The exact return shape IModelRoutingPolicy.ResolveAsync is documented to produce in
// component-technical-specification.md §9 Step 4: "Return the resolved ILlmProviderClient plus
// the resolved model identifier to use."

using AgentPlatform.LlmGateway.Application.Interfaces;

namespace AgentPlatform.LlmGateway.Application.Dtos;

/// <summary>
/// The outcome of <see cref="IModelRoutingPolicy.ResolveAsync"/>: which provider client to call,
/// and which of that provider's models to ask for.
/// </summary>
/// <param name="Client">The resolved provider adapter to call.</param>
/// <param name="ModelId">The specific model identifier to request from <paramref name="Client"/>.</param>
/// <param name="Key">The provider key resolved for this call and this chain entry, or null when the client needs none (the fake provider).</param>
/// <param name="Entry">The chain entry that was chosen, carrying prices when the tenant's routing table records them (used to compute cost); null for a hand-built route.</param>
public sealed record ResolvedRoute(
    ILlmProviderClient Client,
    string ModelId,
    ResolvedProviderKey? Key = null,
    AgentPlatform.LlmGateway.Application.Models.RoutingTableEntry? Entry = null);
