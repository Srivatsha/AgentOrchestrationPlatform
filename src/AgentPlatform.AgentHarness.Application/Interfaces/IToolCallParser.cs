// File: adapts whatever provider-specific function-calling shape an LlmResponse carries into
// this component's own normalized ParsedToolCall - the OCP seam component-technical-specification.md
// §8 names explicitly ("new tool-call formats... handled by swapping IToolCallParser, without
// touching the harness loop"). §8 does not give this interface a full C# signature of its own;
// this file is this chunk's own resolution, deliberately kept to one method so a new provider
// format is a drop-in replacement, never an edit to AgentHarnessService.

using AgentPlatform.AgentHarness.Application.Models;

namespace AgentPlatform.AgentHarness.Application.Interfaces;

/// <summary>
/// Parses an <see cref="LlmResponse"/> into either a final answer or a normalized set of tool
/// calls, independent of which provider's function-calling schema produced the raw response.
/// </summary>
public interface IToolCallParser
{
    /// <summary>
    /// Parses the given response.
    /// </summary>
    /// <param name="response">The Gateway's normalized response for this turn.</param>
    /// <returns>
    /// A <see cref="ToolCallParseResult"/> that is either a final answer or a non-empty list of
    /// normalized tool calls — never both, and never neither.
    /// </returns>
    ToolCallParseResult Parse(LlmResponse response);
}
