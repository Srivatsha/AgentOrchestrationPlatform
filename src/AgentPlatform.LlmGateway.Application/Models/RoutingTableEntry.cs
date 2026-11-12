// File: RoutingTableEntry.cs
// One candidate in a tenant's ordered fallback chain: which provider, which real model id, and, when the
// tenant's routing table records them, the context window and the USD prices per 1,000 input and output
// tokens. Prices are null for appsettings-backed chains and for the fake provider; the cost then falls
// back to the provider client's own rate card.

namespace AgentPlatform.LlmGateway.Application.Models;

/// <summary>A single (provider, model) candidate in a fallback chain.</summary>
/// <param name="ProviderId">The provider id to call.</param>
/// <param name="ModelId">The real model id to send.</param>
/// <param name="ContextWindowTokens">The model's context window, when known.</param>
/// <param name="InputPricePer1KUsd">USD per 1,000 input tokens, when known.</param>
/// <param name="OutputPricePer1KUsd">USD per 1,000 output tokens, when known.</param>
public sealed record RoutingTableEntry(
    string ProviderId,
    string ModelId,
    int? ContextWindowTokens = null,
    decimal? InputPricePer1KUsd = null,
    decimal? OutputPricePer1KUsd = null)
{
    /// <summary>True when both prices are known, so the Gateway can compute the cost itself.</summary>
    public bool HasPrices => InputPricePer1KUsd.HasValue && OutputPricePer1KUsd.HasValue;
}
