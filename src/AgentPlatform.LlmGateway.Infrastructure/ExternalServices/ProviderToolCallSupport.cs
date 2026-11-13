// File: ProviderToolCallSupport.cs
// Shared helpers the two real provider adapters use for tool calling. Provider-specific JSON shapes stay in
// the adapters; this file holds only the pieces that are the same for both:
//   * turning the typed LlmToolDefinition list into validated JSON nodes (name pattern, schema is an object),
//   * normalizing the tool calls a provider returned into the platform's own JSON array
//     [{ "id", "name", "argumentsJson", "malformed" }], and
//   * sanitizing the arguments of an earlier assistant tool call before it is sent back to the provider.
// A malformed tool call (missing id or name, arguments that are not JSON or not an object) is NOT an
// error of the provider call (this includes an id repeated within one response): it is passed on with a "malformed" reason, and the Agent Harness records it
// as a refused tool outcome and never dispatches it.

using System.Text.Json;
using System.Text.Json.Nodes;

using AgentPlatform.LlmGateway.Application.Dtos;

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

/// <summary>Tool-calling helpers shared by the Anthropic and OpenAI adapters.</summary>
internal static class ProviderToolCallSupport
{
    /// <summary>One tool call as a provider returned it, before normalization.</summary>
    /// <param name="Id">The provider's call id, or null when absent.</param>
    /// <param name="Name">The tool name, or null when absent.</param>
    /// <param name="ArgumentsText">The arguments as JSON text (Anthropic: the raw input object text; OpenAI: the arguments string), or null when absent.</param>
    internal sealed record RawToolCall(string? Id, string? Name, string? ArgumentsText);

    /// <summary>Parses a tool definition's schema into a JSON node, refusing anything that is not an object.</summary>
    /// <param name="tool">The tool definition.</param>
    /// <returns>The parsed schema object.</returns>
    /// <exception cref="ArgumentException">When the name breaks the shared pattern or the schema is not a JSON object.</exception>
    public static JsonObject ParseSchema(LlmToolDefinition tool)
    {
        if (!LlmToolDefinition.IsValidName(tool.Name))
        {
            throw new ArgumentException($"Tool name does not match {LlmToolDefinition.NamePattern}.", nameof(tool));
        }

        try
        {
            return JsonNode.Parse(tool.InputSchemaJson) as JsonObject
                ?? throw new ArgumentException("A tool's input schema must be a JSON object.", nameof(tool));
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("A tool's input schema must be valid JSON.", nameof(tool), ex);
        }
    }

    /// <summary>Returns the arguments JSON to send back to a provider for an earlier tool call: the original when it is a JSON object, otherwise an empty object.</summary>
    /// <param name="argumentsJson">The arguments recorded for the call.</param>
    /// <returns>A JSON object node.</returns>
    public static JsonNode ArgumentsForProvider(string? argumentsJson)
    {
        if (!string.IsNullOrWhiteSpace(argumentsJson))
        {
            try
            {
                if (JsonNode.Parse(argumentsJson) is JsonObject obj)
                {
                    return obj;
                }
            }
            catch (JsonException)
            {
                // Malformed arguments were refused earlier; the provider only needs a well-formed history entry.
            }
        }

        return new JsonObject();
    }

    /// <summary>Normalizes the provider's tool calls into the platform's JSON array, marking malformed entries.</summary>
    /// <param name="calls">The calls the provider returned, in order.</param>
    /// <returns>The JSON array text, or null when there are no calls.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Missing or blank id and missing or blank name each mark the entry malformed.
    /// 2. Missing arguments mean an empty object; arguments that are not valid JSON, or valid JSON that is not an object, mark it malformed.
    /// 3. An id already used earlier in the same response marks the later entry malformed (duplicate_id).
    /// 4. The argument text is carried through verbatim so the record shows what the model actually sent.
    /// </remarks>
    public static string? Normalize(IReadOnlyList<RawToolCall> calls)
    {
        if (calls.Count == 0)
        {
            return null;
        }

        var array = new JsonArray();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var call in calls)
        {
            string? malformed = null;
            if (string.IsNullOrWhiteSpace(call.Id))
            {
                malformed = "missing_id";
            }
            else if (string.IsNullOrWhiteSpace(call.Name))
            {
                malformed = "missing_name";
            }

            // A repeated id within one response is flagged here; the Agent Harness then gives the repeat a platform id so
            // the conversation sent back to the provider keeps unique ids (see AgentHarnessService.EnsureUniqueToolCallIds).
            if (!string.IsNullOrWhiteSpace(call.Id) && !seenIds.Add(call.Id))
            {
                malformed ??= "duplicate_id";
            }

            var arguments = string.IsNullOrWhiteSpace(call.ArgumentsText) ? "{}" : call.ArgumentsText;
            try
            {
                using var document = JsonDocument.Parse(arguments);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    malformed ??= "arguments_not_object";
                }
            }
            catch (JsonException)
            {
                malformed ??= "arguments_not_json";
            }

            var entry = new JsonObject
            {
                ["id"] = call.Id ?? string.Empty,
                ["name"] = call.Name ?? string.Empty,
                ["argumentsJson"] = arguments
            };
            if (malformed is not null)
            {
                entry["malformed"] = malformed;
            }

            array.Add(entry);
        }

        return array.ToJsonString();
    }
}
