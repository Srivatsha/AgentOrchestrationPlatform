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
public sealed record HarnessAgentOptions(IToolBinding ToolBinding, string? ModelAlias, int MaxIterations);
