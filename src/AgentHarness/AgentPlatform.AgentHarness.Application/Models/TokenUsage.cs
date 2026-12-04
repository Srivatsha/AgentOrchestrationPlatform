// File: the real, provider-reported token accounting for one LLM call, as opposed to
// AgentTurn's own heuristic pre-call estimate. Kept as its own tiny model so LlmResponse doesn't
// need three separate int properties spelled out inline.

namespace AgentPlatform.AgentHarness.Application.Models;

/// <summary>
/// The token accounting the LLM Gateway reports for one completed call.
/// </summary>
/// <param name="PromptTokens">Tokens consumed by the request's prompt.</param>
/// <param name="CompletionTokens">Tokens consumed by the model's response.</param>
/// <param name="CacheReadTokens">Prompt tokens the provider served from its cache (a subset of <paramref name="PromptTokens"/>); 0 when none.</param>
/// <param name="CacheWriteTokens">Prompt tokens the provider wrote to its cache (a subset of <paramref name="PromptTokens"/>); 0 when none.</param>
/// <param name="CostUsd">The call's cost in US dollars as the Gateway computed it (build-agents-as-tools: summed per agent call for the run record); 0 when unknown.</param>
public sealed record TokenUsage(int PromptTokens, int CompletionTokens, int CacheReadTokens = 0, int CacheWriteTokens = 0, decimal CostUsd = 0m)
{
    /// <summary>The total tokens billed for this call.</summary>
    public int TotalTokens => PromptTokens + CompletionTokens;
}
