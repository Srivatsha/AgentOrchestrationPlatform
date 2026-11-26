// File: LlmResponse.cs
// The normalized response type named in component-technical-specification.md §9's Core contracts
// block. Carries the budget-check outcome (BudgetStatus) so that a run's token budget being
// exceeded "produces a result the caller can halt gracefully on, not a raw exception" (this
// chunk's own Definition of Done) - the call's content is always returned even when a budget was
// just exceeded by it; only the NEXT call is the caller's decision to make.

using AgentPlatform.LlmGateway.Domain.Enums;

namespace AgentPlatform.LlmGateway.Application.Dtos;

/// <summary>
/// The normalized result of one <see cref="Interfaces.ILlmGateway.CompleteAsync"/> call.
/// </summary>
/// <param name="ProviderId">The provider that actually served this call (after routing/fallback).</param>
/// <param name="ModelId">The specific model identifier used.</param>
/// <param name="CompletionText">The (possibly redacted-on-the-way-back) completion content.</param>
/// <param name="PromptTokens">Tokens consumed by the prompt, as reported by the provider.</param>
/// <param name="CompletionTokens">Tokens consumed by the completion, as reported by the provider.</param>
/// <param name="Latency">Wall-clock time the call took, measured by the Gateway around the provider call.</param>
/// <param name="CostUsd">The call's estimated cost in US dollars, as computed by the Gateway from the resolved model's rate card.</param>
/// <param name="BudgetStatus">Whether this call pushed the tenant's daily budget, or the run's own
/// caller-supplied budget, over its ceiling. <see cref="Enums.BudgetStatus.Ok"/> when neither has been exceeded.</param>
/// <param name="IsError">Whether the underlying provider call ultimately failed (after exhausting the fallback chain).</param>
/// <param name="ErrorMessage">The failure detail, when <paramref name="IsError"/> is true.</param>
/// <param name="ToolCallsJson">When the model asked to call tools: a JSON array of <c>{ id, name, argumentsJson }</c> objects (the Harness's normalized shape). Null when it answered in text.</param>
/// <param name="ErrorCategory">A stable category when <paramref name="IsError"/> is true and the cause is one callers act on (for example <c>ProviderKeyMissing</c>); otherwise null.</param>
/// <param name="CacheReadTokens">Prompt tokens the provider served from its prompt cache; already included in <paramref name="PromptTokens"/> (which is the TOTAL input). 0 when none.</param>
/// <param name="CacheWriteTokens">Prompt tokens the provider wrote to its prompt cache; already included in <paramref name="PromptTokens"/>. 0 when none.</param>
/// <param name="ProviderKeyRef">The opaque id of the provider key used for this call (never the key), for attribution; null when no key was used.</param>
public sealed record LlmResponse(
    string ProviderId,
    string ModelId,
    string CompletionText,
    int PromptTokens,
    int CompletionTokens,
    TimeSpan Latency,
    decimal CostUsd,
    BudgetStatus BudgetStatus,
    bool IsError = false,
    string? ErrorMessage = null,
    string? ToolCallsJson = null,
    string? ErrorCategory = null,
    Guid? ProviderKeyRef = null,
    int CacheReadTokens = 0,
    int CacheWriteTokens = 0)
{
    /// <summary>One sentence: the total token count for this call.</summary>
    public int TotalTokens => PromptTokens + CompletionTokens;
}
