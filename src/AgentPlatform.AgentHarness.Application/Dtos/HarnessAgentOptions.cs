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
/// <param name="MaxToolCallsPerResponse">Most tool calls dispatched from one model response (default 8); extra calls in that response are refused with a structured <c>tool_limit_exceeded</c> result and never reach the binding.</param>
/// <param name="MaxToolCallsPerRun">Most tool calls dispatched across the whole node execution (default 32); calls beyond it are refused the same way.</param>
public sealed record HarnessAgentOptions(
    IToolBinding ToolBinding,
    string? ModelAlias,
    int MaxIterations,
    int MaxToolCallsPerResponse = HarnessAgentOptions.DefaultMaxToolCallsPerResponse,
    int MaxToolCallsPerRun = HarnessAgentOptions.DefaultMaxToolCallsPerRun)
{
    /// <summary>Default per-response cap on dispatched tool calls.</summary>
    public const int DefaultMaxToolCallsPerResponse = 8;

    /// <summary>Default per-run (per node execution) cap on dispatched tool calls.</summary>
    public const int DefaultMaxToolCallsPerRun = 32;
}
