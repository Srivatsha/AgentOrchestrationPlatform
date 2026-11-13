// File: the one IToolCallParser implementation this chunk ships. component-technical-specification.md
// §8 asks for a parser "decoupled from any one provider's function-calling schema shape" (OCP);
// this implementation expects LlmResponse.RawToolCallPayload to already be a JSON array in this
// component's own normalized shape ([{ "id", "name", "argumentsJson" }, ...]) - the assumption
// being that whatever adapts a specific provider's real function-calling schema onto ILlmClient
// (the real Gateway integration, wired in at build-agent-runner-executor's composition root)
// does that provider-specific translation once, there, rather than here. A future provider whose
// native shape cannot be translated this cheaply is still an OCP-clean swap: implement a new
// IToolCallParser and register it instead of this one, per this interface's own file header -
// AgentHarnessService never changes.

using System.Text.Json;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentHarness.Domain.ValueObjects;

namespace AgentPlatform.AgentHarness.Infrastructure.ToolCallParsing;

/// <summary>
/// Parses an <see cref="LlmResponse"/> whose <see cref="LlmResponse.RawToolCallPayload"/> is
/// already a JSON array of <c>{ id, name, argumentsJson }</c> objects.
/// </summary>
public sealed class NormalizedJsonToolCallParser : IToolCallParser
{
    // System.Text.Json defaults to case-sensitive property matching, which would silently leave
    // every field empty for a lowerCamelCase payload (the exact bug build-workflow-registry's
    // own CronTriggerTests/WebhookTriggerTests already documented finding) - explicit here so
    // this parser works with the conventional lowerCamelCase JSON its own doc comment promises.
    /// <summary>Case-insensitive JSON options used to deserialize the normalized tool-call payload — see this file's header for why.</summary>
    private static readonly JsonSerializerOptions SerializerOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The wire shape one normalized tool-call entry is expected to deserialize into.</summary>
    private sealed record RawToolCall(string? Id, string? Name, string? ArgumentsJson, string? Malformed = null);

    /// <summary>
    /// Parses the given response.
    /// </summary>
    /// <param name="response">The Gateway's normalized response for this turn.</param>
    /// <returns>A final-answer result if there is no tool-call payload; otherwise a tool-calls result.</returns>
    /// <exception cref="JsonException">Thrown when a non-empty payload is not valid JSON in the expected shape.</exception>
    /// <remarks>
    /// Steps:
    /// 1. If RawToolCallPayload is null or empty, this is a final answer — return the assistant
    ///    text (or an empty string if the model somehow returned neither, which is treated as an
    ///    empty final answer rather than an error, since IToolCallParser's job is normalization,
    ///    not response validation).
    /// 2. Otherwise, deserialize the payload as a JSON array of normalized tool-call objects and
    ///    map each into this component's own ParsedToolCall value object, defaulting a missing
    ///    id, name or arguments (so a nameless call is later refused as an unknown tool). An empty
    ///    array is treated as a final answer. An optional "malformed" reason added by a provider adapter is carried onto
    ///    the call (the Harness refuses such a call as a recorded outcome).
    /// </remarks>
    public ToolCallParseResult Parse(LlmResponse response)
    {
        if (string.IsNullOrWhiteSpace(response.RawToolCallPayload))
        {
            return ToolCallParseResult.FinalAnswer(response.AssistantText ?? string.Empty);
        }

        var rawCalls = JsonSerializer.Deserialize<List<RawToolCall>>(response.RawToolCallPayload, SerializerOptions)
            ?? new List<RawToolCall>();

        // A model (or provider adapter) can leave a field out. Defaulting here, rather than passing a null
        // on, means a call with no name is simply an unknown tool the Harness's allow-list refuses, and a
        // call with no arguments is an empty object - never a NullReferenceException deep in the loop.
        // The fill for a missing id must never equal an id the model did supply in this response, or the two
        // calls would share an id; the fill is bumped (call-1, call-1-1, ...) until it is free.
        var takenIds = new HashSet<string>(
            rawCalls.Where(r => !string.IsNullOrWhiteSpace(r.Id)).Select(r => r.Id!), StringComparer.Ordinal);
        var parsedCalls = rawCalls
            .Select((raw, index) => new ParsedToolCall(
                string.IsNullOrWhiteSpace(raw.Id) ? FillId(index, takenIds) : raw.Id,
                raw.Name ?? string.Empty,
                string.IsNullOrWhiteSpace(raw.ArgumentsJson) ? "{}" : raw.ArgumentsJson,
                string.IsNullOrWhiteSpace(raw.Malformed) ? null : raw.Malformed))
            .ToList();

        return parsedCalls.Count == 0
            ? ToolCallParseResult.FinalAnswer(response.AssistantText ?? string.Empty)
            : ToolCallParseResult.ToolCallRequest(parsedCalls);
    }

    /// <summary>Builds a platform id for a call that arrived without one, guaranteed not to equal any id in <paramref name="takenIds"/>.</summary>
    /// <param name="index">The call's zero-based position in the response.</param>
    /// <param name="takenIds">The model-supplied ids in this response plus fills already issued; updated with the id chosen.</param>
    /// <returns>An unused id starting <c>call-{index+1}</c>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Start from call-{index+1}.
    /// 2. While that id is taken, append -1, -2, ... until it is free, then record it as taken.
    /// </remarks>
    private static string FillId(int index, HashSet<string> takenIds)
    {
        var candidate = $"call-{index + 1}";
        var n = 1;
        while (!takenIds.Add(candidate))
        {
            candidate = $"call-{index + 1}-{n++}";
        }

        return candidate;
    }
}
