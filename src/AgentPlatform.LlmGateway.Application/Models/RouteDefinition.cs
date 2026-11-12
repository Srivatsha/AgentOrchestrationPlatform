// File: RouteDefinition.cs
// The admin-facing shape of one logical route and its ordered chain, plus the input shape for one chain
// entry. A route is an Alias (what an agent version pins) or a ComplexityHint (what a harness node names).

namespace AgentPlatform.LlmGateway.Application.Models;

/// <summary>One entry of a route's chain as an Admin edits it.</summary>
/// <param name="ProviderId">A known provider id.</param>
/// <param name="ModelId">The real model id (non-empty).</param>
/// <param name="ContextWindowTokens">Context window, when known (positive).</param>
/// <param name="InputPricePer1KUsd">USD per 1,000 input tokens (zero or more), when known.</param>
/// <param name="OutputPricePer1KUsd">USD per 1,000 output tokens (zero or more), when known.</param>
/// <param name="Enabled">False skips the entry without deleting it.</param>
public sealed record RouteChainEntryInput(
    string ProviderId,
    string ModelId,
    int? ContextWindowTokens,
    decimal? InputPricePer1KUsd,
    decimal? OutputPricePer1KUsd,
    bool Enabled);

/// <summary>A stored route with its chain, ordered by position (first is tried first).</summary>
/// <param name="RouteKind">"Alias" or "ComplexityHint".</param>
/// <param name="RouteKey">The alias or hint name.</param>
/// <param name="UpdatedAt">When the route last changed (UTC).</param>
/// <param name="UpdatedByUserId">Who last changed it, or null for a seeded route.</param>
/// <param name="Chain">The ordered chain.</param>
public sealed record RouteDefinition(
    string RouteKind,
    string RouteKey,
    DateTime UpdatedAt,
    Guid? UpdatedByUserId,
    IReadOnlyList<RouteChainEntryInput> Chain);
