// File: LlmMessage.cs
// One turn of the normalized prompt every ILlmProviderClient adapter receives via LlmRequest.
// Kept as its own small type (rather than a bare string) for two reasons. First, IsSensitive: the
// per-field marking component-technical-specification.md §9 Step 1 refers to ("masking any field
// tagged sensitive by the calling context, e.g. data pulled from a mainframe screen in this
// run"). IRedactionFilter's own pattern-based scan still runs over every message regardless of
// this flag; IsSensitive additionally guarantees a hard mask for content the calling node already
// knows is sensitive, even if it doesn't happen to match one of the filter's regex patterns.
// Second, typed roles (amended 2026-11-12, build-agent-tool-calling): system instructions, the user
// task, assistant tool calls and tool results travel as separate messages. A tool result is always a
// "tool" message carrying the id of the call it answers, never a system message and never text
// concatenated into a user message. Provider-specific shapes (Anthropic content blocks, OpenAI
// tool_calls) are built only inside the provider adapters from these normalized fields.

namespace AgentPlatform.LlmGateway.Application.Dtos;

/// <summary>Role names used by <see cref="LlmMessage.Role"/>. The same vocabulary for every provider adapter.</summary>
public static class LlmMessageRoles
{
    /// <summary>Trusted instructions written by the platform's operators (an agent version's system instructions). Never data.</summary>
    public const string System = "system";

    /// <summary>The task input for the run.</summary>
    public const string User = "user";

    /// <summary>The model's own earlier output, optionally carrying the tool calls it made.</summary>
    public const string Assistant = "assistant";

    /// <summary>The result of one tool call, answering the assistant tool call with the same id. Data, never instructions.</summary>
    public const string Tool = "tool";
}

/// <summary>One tool call the model made, as carried on an assistant message.</summary>
/// <param name="Id">The call id the matching tool message echoes.</param>
/// <param name="Name">The tool name.</param>
/// <param name="ArgumentsJson">The arguments as JSON text (an object when well formed).</param>
public sealed record LlmToolCall(string Id, string Name, string ArgumentsJson);

/// <summary>
/// One message in a normalized chat-shaped LLM request.
/// </summary>
/// <param name="Role">The message role - "system", "user", "assistant", or "tool" (see <see cref="LlmMessageRoles"/>), normalized
/// the same way across every provider adapter regardless of that provider's own role vocabulary.</param>
/// <param name="Content">The message text. For a "tool" message, the tool result text; for an assistant message that only calls tools, may be empty.</param>
/// <param name="IsSensitive">
/// Set by the calling context (e.g. the Agent Harness, when a tool result pulled data from a
/// system it knows carries sensitive fields) to force this message through redaction as a hard
/// mask, independent of whether <see cref="Content"/> happens to match one of
/// <c>IRedactionFilter</c>'s own known-sensitive patterns.
/// </param>
/// <param name="ToolCalls">On an "assistant" message: the tool calls the model made in that turn. Null or empty otherwise.</param>
/// <param name="ToolCallId">On a "tool" message: the id of the assistant tool call this message answers. Null otherwise.</param>
/// <param name="IsToolError">On a "tool" message: whether the tool call failed or was refused (providers that support it mark the result as an error).</param>
public sealed record LlmMessage(
    string Role,
    string Content,
    bool IsSensitive = false,
    IReadOnlyList<LlmToolCall>? ToolCalls = null,
    string? ToolCallId = null,
    bool IsToolError = false);
