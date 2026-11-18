// File: the Domain-level record of how a previously parsed tool call turned out, once invoked.
// Kept distinct from Application's ToolInvocationResult (the shape IToolInvoker actually
// returns) on purpose: Domain cannot reference an Application-level DTO, and this is the
// smaller, append-to-context-only projection AgentTurn/AgentContext actually need to retain -
// AgentHarnessService is what maps a ToolInvocationResult down into one of these.

namespace AgentPlatform.AgentHarness.Domain.ValueObjects;

/// <summary>
/// The recorded result of one tool call, as retained in the conversation transcript for the
/// next LLM call to see.
/// </summary>
/// <param name="ToolCallId">Matches the originating <see cref="ParsedToolCall.ToolCallId"/>.</param>
/// <param name="Succeeded">Whether the tool invocation completed without error.</param>
/// <param name="ResultJson">
/// The tool's output, already trimmed/summarized at the connector per
/// component-technical-specification.md §10 — the harness never re-trims here.
/// </param>
public sealed record ToolCallOutcome(string ToolCallId, bool Succeeded, string ResultJson);
