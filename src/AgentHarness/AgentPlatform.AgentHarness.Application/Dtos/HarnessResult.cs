// File: the output of IAgentHarness.RunTurnAsync. HarnessOutcome is deliberately a graceful
// enum, not an exception type, for both of its non-happy-path cases - mirroring §9's own
// documented pattern for the Gateway's token-budget signal ("mark the result accordingly so the
// caller can halt gracefully") rather than making the calling INodeExecutor catch an exception
// for what is, from the graph's perspective, an ordinary and expected outcome of this node.

using AgentPlatform.AgentHarness.Domain.Entities;

namespace AgentPlatform.AgentHarness.Application.Dtos;

/// <summary>How a <see cref="Interfaces.IAgentHarness.RunTurnAsync"/> call concluded.</summary>
public enum HarnessOutcome
{
    /// <summary>The model returned a final answer with no further tool calls.</summary>
    FinalAnswer,

    /// <summary>
    /// The internal tool-call loop reached its configured maximum iteration count without the
    /// model producing a final answer — the runaway-loop guard, independent of any model-side
    /// stopping behavior. Distinct from, and not to be confused with, the workflow graph's own
    /// loop-back edges: this only ever means "one node's own reasoning loop ran too long," never
    /// anything about how many times the graph has revisited a node.
    /// </summary>
    MaxIterationsExceeded,

    /// <summary>The LLM Gateway reported the run's token budget exceeded during this turn sequence; the caller should halt gracefully.</summary>
    LlmBudgetExceeded,

    /// <summary>Agent runs only: the prompt (instructions, tools and context) still does not fit the agent's MaxContextTokens after compaction.</summary>
    ContextLimitExceeded,

    /// <summary>Agent runs only: the LLM call itself failed (for example an unknown model alias or a provider outage). See <see cref="HarnessResult.ErrorMessage"/>.</summary>
    LlmCallFailed,

    /// <summary>Agent runs with a result submission contract only: the model called the submit tool with a result that validated. See <see cref="HarnessResult.SubmittedResultJson"/>.</summary>
    ResultSubmitted,

    /// <summary>Agent runs with a result submission contract only: the model's submission was missing or invalid and its one repair attempt did not fix it. See <see cref="HarnessResult.ResultErrors"/>.</summary>
    ResultInvalid,

    /// <summary>Agent runs only: a tool reported a platform fault (for example no browser could be started). The loop stopped at once, the model was not called again and the error was not handed to it. See <see cref="HarnessResult.ErrorMessage"/> (the tool's own error JSON) and the last entry of <see cref="HarnessResult.ToolCalls"/>.</summary>
    ToolPlatformFault
}

/// <summary>The result of one <see cref="Interfaces.IAgentHarness.RunTurnAsync"/> call.</summary>
/// <param name="Outcome">How the call concluded.</param>
/// <param name="FinalAnswerText">The model's final answer text, when <paramref name="Outcome"/> is <see cref="HarnessOutcome.FinalAnswer"/>; otherwise <c>null</c>.</param>
/// <param name="FinalContext">The context as of the end of this call, including whatever compaction passes ran.</param>
/// <param name="IterationsUsed">How many assemble/call/parse/invoke iterations this call actually ran.</param>
/// <param name="ToolCalls">Agent runs only: every tool call the model requested, in order, including refusals. Empty for harness.turn.</param>
/// <param name="ErrorMessage">Agent runs only: the failure detail when <see cref="HarnessOutcome.LlmCallFailed"/>.</param>
/// <param name="SubmittedResultJson">The validated arguments of the submit tool when <see cref="HarnessOutcome.ResultSubmitted"/>; otherwise null.</param>
/// <param name="ResultErrors">The validation problems of the last rejected submission when <see cref="HarnessOutcome.ResultInvalid"/>; otherwise null. Lines may name instance properties, so callers must not log them.</param>
public sealed record HarnessResult(
    HarnessOutcome Outcome,
    string? FinalAnswerText,
    AgentContext FinalContext,
    int IterationsUsed,
    IReadOnlyList<HarnessToolCallRecord>? ToolCalls = null,
    string? ErrorMessage = null,
    string? SubmittedResultJson = null,
    IReadOnlyList<string>? ResultErrors = null);
