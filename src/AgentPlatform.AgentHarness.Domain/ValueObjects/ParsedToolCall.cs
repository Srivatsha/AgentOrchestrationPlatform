// File: the harness's own, provider-agnostic shape for "the model asked to call a tool."
// This is deliberately the one and only shape IToolCallParser implementations are allowed to
// produce, regardless of which provider's raw function-calling schema they parsed - the whole
// point of IToolCallParser being swappable (OCP, per component-technical-specification.md §8) is
// that everything above this type never has to know or care what the wire format looked like.

namespace AgentPlatform.AgentHarness.Domain.ValueObjects;

/// <summary>
/// A single tool call the model requested, normalized away from whichever provider-specific
/// function-calling schema produced it.
/// </summary>
/// <param name="ToolCallId">
/// The provider-issued (or parser-assigned, if the provider has none) identifier correlating
/// this call to its eventual result — carried through so the result can be matched back up.
/// </param>
/// <param name="ToolName">The name of the tool/connector capability being invoked.</param>
/// <param name="ArgumentsJson">
/// The tool call's arguments, already normalized to a JSON object string regardless of how the
/// origin provider encoded them (for a malformed call, the text exactly as the model sent it).
/// </param>
/// <param name="MalformedReason">
/// Set (for example <c>arguments_not_json</c>) when the provider adapter found the call malformed: a missing id or name, or
/// arguments that are not a JSON object. A malformed call is refused as a recorded tool outcome and never dispatched.
/// Null for a well-formed call.
/// </param>
public sealed record ParsedToolCall(string ToolCallId, string ToolName, string ArgumentsJson, string? MalformedReason = null);
