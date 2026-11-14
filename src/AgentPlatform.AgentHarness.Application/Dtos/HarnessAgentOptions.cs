// File: HarnessAgentOptions.cs
// The optional "run as a pinned agent" settings on a HarnessRequest. A request without these
// (harness.turn) behaves exactly as it always has. With them, the Harness uses the supplied tool
// binding as the only tool path, the agent's own iteration ceiling, a strict context limit, and a
// model alias carried through to the LLM Gateway's routing.

using AgentPlatform.AgentHarness.Application.Interfaces;

namespace AgentPlatform.AgentHarness.Application.Dtos;

/// <summary>Settings that make a <see cref="HarnessRequest"/> an agent run with a fixed tool set and limits.</summary>
/// <param name="ToolBinding">The per-request allow-list and dispatcher. Every tool call is checked against it before dispatch.</param>
/// <param name="ModelAlias">The agent's logical model alias, or null for the tenant default route. Never a provider key or a real model id.</param>
/// <param name="MaxIterations">The agent version's iteration ceiling (LLM calls); replaces the Harness default for this request.</param>
/// <param name="MaxToolCallsPerResponse">Most tool calls the model may make in one response (every call counts: dispatched, malformed, unknown or refused). agent.invoke passes the pinned version's cap lowered to the tenant maximum; the constant default is only a fallback for other callers; extra calls in that response are refused with a structured <c>tool_limit_exceeded</c> result and never reach the binding.</param>
/// <param name="MaxToolCallsPerRun">Most tool calls the model may make across the whole node execution (every call counts: dispatched, malformed, unknown or refused) (agent.invoke passes the pinned version's per-node cap lowered to the tenant maximum; the constant default is only a fallback); calls beyond it are refused the same way.</param>
public sealed record HarnessAgentOptions(
    IToolBinding ToolBinding,
    string? ModelAlias,
    int MaxIterations,
    int MaxToolCallsPerResponse = HarnessAgentOptions.DefaultMaxToolCallsPerResponse,
    int MaxToolCallsPerRun = HarnessAgentOptions.DefaultMaxToolCallsPerRun)
{
    /// <summary>Fallback per-response cap for a caller that supplies none; agent.invoke never relies on it (its cap is data on the agent version).</summary>
    public const int DefaultMaxToolCallsPerResponse = 8;

    /// <summary>Fallback per-run (per node execution) cap for a caller that supplies none; agent.invoke never relies on it.</summary>
    public const int DefaultMaxToolCallsPerRun = 32;
}
