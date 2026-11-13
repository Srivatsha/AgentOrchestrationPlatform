// File: LlmSettingsContracts.cs
// Wire shapes for the LLM settings endpoints: the tenant routing table, the tenant "require project keys"
// setting, provider key metadata, and the usage report. JSON is camelCase (ASP.NET Core defaults).
//
// SECURITY: no response type here has a field that could hold a provider key; the only place a key travels
// is the request body of the two PUT .../provider-keys/{providerId} endpoints (SetProviderKeyHttpRequest),
// and it is never echoed. SetProviderKeyHttpRequest redacts the key from its own ToString/PrintMembers, so a
// stray log or exception that formats the request cannot leak it. Request types use nullable members so a missing field becomes a clear 400 from the
// service's value-free validation rather than a model-binding message.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Body of PUT /api/v1/llm/provider-keys/{providerId} and the project equivalent. The key is write-only.</summary>
/// <param name="ApiKey">The provider API key. 16 to 512 characters, no whitespace or control characters. Never returned.</param>
public sealed record SetProviderKeyHttpRequest(string? ApiKey)
{
    /// <summary>Appends the redacted member text used by the record's ToString.</summary>
    /// <param name="builder">The builder the generated ToString supplies.</param>
    /// <returns>True, after writing a redacted placeholder in place of the key.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Write only whether a key was present, never any part of it.
    /// </remarks>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("ApiKey = ").Append(ApiKey is null ? "(none)" : "[redacted]");
        return true;
    }
}

/// <summary>Display-safe facts about one provider key slot.</summary>
/// <param name="ProviderId">The provider id ("anthropic" or "openai").</param>
/// <param name="IsSet">Whether a key is stored.</param>
/// <param name="Last4">The last four characters, or null when not set.</param>
/// <param name="UpdatedAt">When it was last set or replaced (UTC), or null.</param>
/// <param name="UpdatedByUserId">Who last changed it, or null.</param>
/// <param name="StorageKind">"Vault" or "Encrypted", or null when not set.</param>
public sealed record ProviderKeyMetadataHttpResponse(
    string ProviderId,
    bool IsSet,
    string? Last4,
    DateTime? UpdatedAt,
    Guid? UpdatedByUserId,
    string? StorageKind);

/// <summary>Response of the provider-key list endpoints.</summary>
/// <param name="Keys">One entry per key-using provider, set or not.</param>
/// <param name="StorageConfigured">False when the server has neither Vault nor a key-encryption key, so setting a key will be refused.</param>
public sealed record ProviderKeyListHttpResponse(IReadOnlyList<ProviderKeyMetadataHttpResponse> Keys, bool StorageConfigured);

/// <summary>Body of PUT /api/v1/llm/settings and its response.</summary>
/// <param name="RequireProjectKeys">When true, a call from a project with no key of its own is refused (the tenant default is not used).</param>
public sealed record LlmSettingsHttpBody(bool RequireProjectKeys);

/// <summary>One entry of a route chain in a request.</summary>
/// <param name="ProviderId">A known provider id.</param>
/// <param name="ModelId">The real model id.</param>
/// <param name="ContextWindowTokens">Optional context window (positive).</param>
/// <param name="InputPricePer1KUsd">Optional USD per 1,000 input tokens (0 or more).</param>
/// <param name="OutputPricePer1KUsd">Optional USD per 1,000 output tokens (0 or more).</param>
/// <param name="Enabled">Defaults to true when omitted.</param>
public sealed record RouteChainEntryHttpRequest(
    string? ProviderId,
    string? ModelId,
    int? ContextWindowTokens,
    decimal? InputPricePer1KUsd,
    decimal? OutputPricePer1KUsd,
    bool? Enabled);

/// <summary>Body of PUT /api/v1/llm/routes/{routeKind}/{routeKey}: replaces the whole ordered chain.</summary>
/// <param name="Chain">The new chain, first entry tried first.</param>
public sealed record PutRouteHttpRequest(IReadOnlyList<RouteChainEntryHttpRequest>? Chain);

/// <summary>Body of POST /api/v1/llm/routes.</summary>
/// <param name="RouteKind">"Alias" or "ComplexityHint".</param>
/// <param name="RouteKey">The alias or hint name (letters, digits, '.', '_', '-', up to 100).</param>
/// <param name="Chain">The ordered chain.</param>
public sealed record CreateRouteHttpRequest(string? RouteKind, string? RouteKey, IReadOnlyList<RouteChainEntryHttpRequest>? Chain);

/// <summary>One entry of a route chain in a response.</summary>
/// <param name="Position">One-based position; 1 is tried first.</param>
/// <param name="ProviderId">The provider id.</param>
/// <param name="ModelId">The real model id.</param>
/// <param name="ContextWindowTokens">Context window, or null.</param>
/// <param name="InputPricePer1KUsd">USD per 1,000 input tokens, or null.</param>
/// <param name="OutputPricePer1KUsd">USD per 1,000 output tokens, or null.</param>
/// <param name="Enabled">False means the entry is skipped.</param>
public sealed record RouteChainEntryHttpResponse(
    int Position,
    string ProviderId,
    string ModelId,
    int? ContextWindowTokens,
    decimal? InputPricePer1KUsd,
    decimal? OutputPricePer1KUsd,
    bool Enabled);

/// <summary>One route with its chain.</summary>
/// <param name="RouteKind">"Alias" or "ComplexityHint".</param>
/// <param name="RouteKey">The alias or hint name.</param>
/// <param name="UpdatedAt">Last change (UTC).</param>
/// <param name="UpdatedByUserId">Last editor, or null for a seeded route.</param>
/// <param name="Chain">The ordered chain.</param>
public sealed record RouteHttpResponse(
    string RouteKind,
    string RouteKey,
    DateTime UpdatedAt,
    Guid? UpdatedByUserId,
    IReadOnlyList<RouteChainEntryHttpResponse> Chain);

/// <summary>Response of GET /api/v1/llm/routes.</summary>
/// <param name="Routes">The tenant's routes.</param>
/// <param name="KnownProviders">The provider ids a chain entry may name.</param>
public sealed record RouteListHttpResponse(IReadOnlyList<RouteHttpResponse> Routes, IReadOnlyList<string> KnownProviders);

/// <summary>One aggregated usage row; dimensions not grouped by are null.</summary>
/// <param name="ProjectId">Project (grouped by project), null otherwise or for unattributed calls.</param>
/// <param name="ProjectName">Project name when known.</param>
/// <param name="UserId">User (grouped by user), null otherwise or for unattributed calls.</param>
/// <param name="UserDisplayName">User display name when known.</param>
/// <param name="Provider">Provider (grouped by model).</param>
/// <param name="Model">Model id (grouped by model).</param>
/// <param name="Day">UTC day as yyyy-MM-dd (grouped by day).</param>
/// <param name="PromptTokens">Summed prompt tokens.</param>
/// <param name="CompletionTokens">Summed completion tokens.</param>
/// <param name="CostUsd">Summed cost in USD.</param>
/// <param name="CallCount">Number of calls.</param>
public sealed record UsageRowHttpResponse(
    Guid? ProjectId,
    string? ProjectName,
    Guid? UserId,
    string? UserDisplayName,
    string? Provider,
    string? Model,
    string? Day,
    long PromptTokens,
    long CompletionTokens,
    decimal CostUsd,
    int CallCount);

/// <summary>Totals over the same filter as the rows.</summary>
/// <param name="PromptTokens">Summed prompt tokens.</param>
/// <param name="CompletionTokens">Summed completion tokens.</param>
/// <param name="CostUsd">Summed cost in USD.</param>
/// <param name="CallCount">Number of calls.</param>
public sealed record UsageTotalsHttpResponse(long PromptTokens, long CompletionTokens, decimal CostUsd, int CallCount);

/// <summary>Response of GET /api/v1/usage.</summary>
/// <param name="From">First UTC day included (yyyy-MM-dd).</param>
/// <param name="To">Last UTC day included (yyyy-MM-dd).</param>
/// <param name="GroupBy">The dimensions used, in canonical order (project, user, model, day).</param>
/// <param name="Rows">The aggregated rows.</param>
/// <param name="Totals">Totals over all rows.</param>
public sealed record UsageHttpResponse(
    string From,
    string To,
    IReadOnlyList<string> GroupBy,
    IReadOnlyList<UsageRowHttpResponse> Rows,
    UsageTotalsHttpResponse Totals);
