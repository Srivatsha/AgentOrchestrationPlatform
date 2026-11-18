// File: the small, closed set of speakers that can appear in an AgentContext's turn history.
// Kept separate from AgentTurn itself so both AgentTurn and any future Application/Infrastructure
// code that needs to reason about "who said this" (e.g. the prompt assembler deciding how to
// render a turn) share exactly one definition.

namespace AgentPlatform.AgentHarness.Domain.Enums;

/// <summary>
/// Identifies which party produced a given <c>AgentTurn</c> in an agent's reasoning transcript.
/// </summary>
public enum AgentTurnRole
{
    /// <summary>The system/instruction turn — typically the pinned original task instructions.</summary>
    System,

    /// <summary>A user- or caller-supplied turn (e.g. the node's input payload).</summary>
    User,

    /// <summary>An assistant turn produced by the LLM — may carry tool calls, a final answer, or both.</summary>
    Assistant,

    /// <summary>The structured result of a tool invocation, appended back into context for the next LLM call.</summary>
    ToolResult
}
