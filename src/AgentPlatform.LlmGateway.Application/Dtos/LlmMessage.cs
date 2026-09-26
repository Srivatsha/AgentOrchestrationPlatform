// File: LlmMessage.cs
// One turn of the normalized prompt every ILlmProviderClient adapter receives via LlmRequest.
// Kept as its own small type (rather than a bare string) specifically to carry IsSensitive - the
// per-field marking component-technical-specification.md §9 Step 1 refers to ("masking any field
// tagged sensitive by the calling context, e.g. data pulled from a mainframe screen in this
// run"). IRedactionFilter's own pattern-based scan still runs over every message regardless of
// this flag; IsSensitive additionally guarantees a hard mask for content the calling node already
// knows is sensitive, even if it doesn't happen to match one of the filter's regex patterns.

namespace AgentPlatform.LlmGateway.Application.Dtos;

/// <summary>
/// One message in a normalized chat-shaped LLM request.
/// </summary>
/// <param name="Role">The message role - "system", "user", "assistant", or "tool", normalized
/// the same way across every provider adapter regardless of that provider's own role vocabulary.</param>
/// <param name="Content">The message text.</param>
/// <param name="IsSensitive">
/// Set by the calling context (e.g. the Agent Harness, when a tool result pulled data from a
/// system it knows carries sensitive fields) to force this message through redaction as a hard
/// mask, independent of whether <see cref="Content"/> happens to match one of
/// <c>IRedactionFilter</c>'s own known-sensitive patterns.
/// </param>
public sealed record LlmMessage(string Role, string Content, bool IsSensitive = false);
