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
public sealed record ResolvedRoute(ILlmProviderClient Client, string ModelId);
