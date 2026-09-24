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
    LlmBudgetExceeded
}

/// <summary>The result of one <see cref="Interfaces.IAgentHarness.RunTurnAsync"/> call.</summary>
/// <param name="Outcome">How the call concluded.</param>
/// <param name="FinalAnswerText">The model's final answer text, when <paramref name="Outcome"/> is <see cref="HarnessOutcome.FinalAnswer"/>; otherwise <c>null</c>.</param>
/// <param name="FinalContext">The context as of the end of this call, including whatever compaction passes ran.</param>
/// <param name="IterationsUsed">How many assemble/call/parse/invoke iterations this call actually ran.</param>
public sealed record HarnessResult(
    HarnessOutcome Outcome,
    string? FinalAnswerText,
    AgentContext FinalContext,
    int IterationsUsed);
