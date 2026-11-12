// File: the Harness-side shape of component-technical-specification.md §9's LlmResponse. §9's
// LSP clause requires every provider adapter to "return the same normalized LlmResponse,
// including how it reports rate-limit errors" but stops short of enumerating every property -
// in particular it does not say tool calls arrive already parsed into a structured type. This
// chunk reads that choice deliberately: §8's own OCP rationale for IToolCallParser ("new
// tool-call formats... handled by swapping IToolCallParser, without touching the harness loop")
// only makes sense if there is still provider-shaped parsing work left to do on this side of the
// Gateway boundary - so LlmResponse carries the tool-call portion of the model's output as an
// opaque, still-provider-shaped JSON blob (RawToolCallPayload), and IToolCallParser is exactly
// the seam that turns it into this component's own ParsedToolCall. AssistantText and
// RawToolCallPayload are independent: a pure-tool-call turn may have null AssistantText, and a
// pure-final-answer turn has a null RawToolCallPayload.

namespace AgentPlatform.AgentHarness.Application.Models;

/// <summary>
/// A normalized LLM completion response, as returned by <see cref="Interfaces.ILlmClient"/>.
/// </summary>
/// <param name="AssistantText">The model's free-text content, if any.</param>
/// <param name="RawToolCallPayload">
/// The model's tool-call output, if any, still in whichever shape the originating provider used —
/// <see cref="Interfaces.IToolCallParser"/> is the only place this is interpreted.
/// </param>
/// <param name="Usage">The real, provider-reported token accounting for this call.</param>
/// <param name="BudgetExceeded">
/// Set by the Gateway when this call pushed the run's token budget over its configured limit —
/// per §9 Step 5, the caller halts gracefully on this rather than reacting to a raw exception.
/// </param>
/// <param name="ErrorMessage">Set when the call itself failed (provider outage, unknown model alias). Agent runs treat it as a failure; harness.turn ignores it, as it always has.</param>
public sealed record LlmResponse(
    string? AssistantText,
    string? RawToolCallPayload,
    TokenUsage Usage,
    bool BudgetExceeded,
    string? ErrorMessage = null);
