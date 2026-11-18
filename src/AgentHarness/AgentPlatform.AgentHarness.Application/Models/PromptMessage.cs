// File: PromptMessage.cs
// One typed message of an assembled agent prompt (spec section 8, amended 2026-11-12 by
// build-agent-tool-calling). Agent runs send the Gateway a list of these instead of one flattened
// string, so that system instructions, the user task, the model's own tool calls and tool results
// each travel in their own role. A tool result is always a Tool message answering one tool call id:
// it is data, and it can never become a system instruction or text inside a user message.

using AgentPlatform.AgentHarness.Domain.ValueObjects;

namespace AgentPlatform.AgentHarness.Application.Models;

/// <summary>The role of a <see cref="PromptMessage"/>.</summary>
public enum PromptMessageRole
{
    /// <summary>Trusted instructions from the node's own definition (the agent version's system instructions). Nothing else is ever System.</summary>
    System,

    /// <summary>The task input, and any text summarizing earlier context.</summary>
    User,

    /// <summary>The model's earlier output, optionally with the tool calls it made.</summary>
    Assistant,

    /// <summary>The result of one tool call. Data, never instructions.</summary>
    Tool
}

/// <summary>One typed message in an assembled prompt.</summary>
/// <param name="Role">Who the message is from.</param>
/// <param name="Content">The text. For a Tool message, the tool result JSON; for an Assistant message that only calls tools, empty.</param>
/// <param name="ToolCalls">For an Assistant message: the tool calls the model made in that turn.</param>
/// <param name="ToolCallId">For a Tool message: the id of the call being answered.</param>
/// <param name="IsToolError">For a Tool message: true when the call failed or was refused.</param>
public sealed record PromptMessage(
    PromptMessageRole Role,
    string Content,
    IReadOnlyList<ParsedToolCall>? ToolCalls = null,
    string? ToolCallId = null,
    bool IsToolError = false);
