// File: LlmCallTelemetry.cs
// The use-case input shape a caller (the LLM Gateway, and only the LLM Gateway - see
// this chunk's "Do not" list) hands to ILlmSpanEmitter.EmitLlmCallSpan. Deliberately
// excludes RunId/TenantId: per component-technical-specification.md §13, those are
// "inherited from the ambient trace context set by ITraceEnricher - never re-derived",
// so this DTO only carries what's genuinely specific to one LLM call. NodeId *is*
// included here (rather than treated as ambient) because, unlike Run/Tenant/Version,
// it changes on every call within the same run - it isn't something EnrichCurrentTrace
// attaches once.

using AgentPlatform.Observability.Domain.ValueObjects;

namespace AgentPlatform.Observability.Application.Dtos;

/// <summary>
/// Everything about a single LLM call needed to emit an OpenInference-shaped span for it.
/// Prompt/completion text is expected to be the same content the Gateway sent/received
/// outbound - <see cref="Interfaces.ILlmSpanEmitter"/> is responsible for redacting it
/// again before it's ever attached to an exported span.
/// </summary>
/// <param name="NodeId">The workflow graph node that triggered this LLM call.</param>
/// <param name="ModelId">The provider-specific model identifier (e.g. "gpt-4o", "claude-sonnet-5").</param>
/// <param name="Provider">The upstream provider name (e.g. "openai", "anthropic").</param>
/// <param name="PromptTokens">Tokens consumed by the prompt.</param>
/// <param name="CompletionTokens">Tokens consumed by the completion.</param>
/// <param name="Latency">Wall-clock time the call took.</param>
/// <param name="CostUsd">The call's estimated cost in US dollars.</param>
/// <param name="PromptText">The raw (pre-redaction) prompt content.</param>
/// <param name="CompletionText">The raw (pre-redaction) completion content.</param>
/// <param name="IsError">Whether the call failed - error spans are always kept regardless of sampling.</param>
/// <param name="ErrorMessage">The failure detail, when <paramref name="IsError"/> is true.</param>
/// <param name="ProjectId">The project the call is attributed to (attribution only), or null.</param>
/// <param name="UserId">The user the call is attributed to, or null for a trigger-started run.</param>
/// <param name="ProviderKeyRef">Opaque key reference kept for the ledger; the emitter NEVER puts it on a span or metric.</param>
/// <param name="RunId">The run this call belongs to when the caller knows it; the emitter prefers it over ambient baggage.</param>
/// <param name="TenantId">The tenant this call belongs to when the caller knows it; the emitter prefers it over ambient baggage.</param>
public sealed record LlmCallTelemetry(
    NodeId NodeId,
    string ModelId,
    string Provider,
    int PromptTokens,
    int CompletionTokens,
    TimeSpan Latency,
    decimal CostUsd,
    string PromptText,
    string CompletionText,
    bool IsError = false,
    string? ErrorMessage = null,
    Guid? ProjectId = null,
    Guid? UserId = null,
    Guid? ProviderKeyRef = null,
    Guid? RunId = null,
    Guid? TenantId = null)
{
    /// <summary>
    /// One sentence: the total token count for this call.
    /// </summary>
    public int TotalTokens => PromptTokens + CompletionTokens;
}
