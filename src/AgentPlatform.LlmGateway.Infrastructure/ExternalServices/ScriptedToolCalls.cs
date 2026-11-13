// File: ScriptedToolCalls.cs
// The deterministic "model behaviour" FakeLlmProviderClient uses when a request offers tools. There is
// no live provider key in this environment, so tool calling has to be provable with a scripted model
// that is real code, not a mock: given the same prompt and tool schemas it always produces the same
// tool call, never anything random or time-based.
//
// Script rules, in order:
//   0. Directive parsing is OFF unless the fake provider is built with allowScriptedToolCalls (config key
//      LlmGateway:FakeProvider:AllowScriptedToolCalls, default false). With it off, rule 1 is skipped
//      entirely, so a FAKE_TOOL_CALL: line in a prompt (for example bound upstream data) is just text and
//      the fake follows rules 2 and 3.
//   1. A line in the prompt of the form  FAKE_TOOL_CALL: {"name":"x","arguments":{...},"repeat":true}
//      scripts the call exactly. The name need not be one of the offered tools (that is how tests
//      prove a tool outside the allow-list is refused). "repeat":true keeps calling after tool results
//      (how tests prove the iteration ceiling).
//   2. Otherwise, call the first offered tool with arguments built from its schema's required properties.
//   3. Once the prompt already contains a tool result, answer in text instead (return null), unless
//      the script said repeat.
// The offered schema shape is the platform's own: one JSON object per tool with "name",
// "description" and "input_schema" (a JSON Schema object).

using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

/// <summary>Builds the scripted, deterministic tool calls the fake provider emits when tools are offered.</summary>
internal static class ScriptedToolCalls
{
    private const string Directive = "FAKE_TOOL_CALL:";

    private const string ToolResultMarker = "[tool-result]";

    /// <summary>
    /// Decides whether the fake model calls a tool on this request, and if so which.
    /// </summary>
    /// <param name="promptText">The whole prompt text sent to the provider (already redacted).</param>
    /// <param name="toolSchemas">The tool schemas offered with the request (at least one).</param>
    /// <param name="allowDirective">Whether a <c>FAKE_TOOL_CALL:</c> directive in the prompt is honoured; false ignores it and uses the default first-offered-tool behaviour.</param>
    /// <param name="hasToolMessage">True when the request carries a typed <c>tool</c> role message (a tool result), which counts like the text marker.</param>
    /// <param name="priorToolResults">How many tool results the prompt already carries; the call id is <c>fake-call-{n+1}</c> so a repeating script never reuses an id (the Harness refuses a reused id as duplicate_id).</param>
    /// <returns>A JSON array <c>[{ id, name, argumentsJson }]</c> for the Harness's normalized parser, or null for "answer in text".</returns>
    /// <remarks>
    /// Steps:
    /// 1. Only when allowDirective is true, look for a scripted directive line and parse it (an unparseable directive is ignored); otherwise there is never a script.
    /// 2. If a tool result is already in the prompt, stop unless the directive asked to repeat.
    /// 3. With no directive, pick the first offered tool and synthesize arguments from its required properties.
    /// 4. Emit one call with a deterministic id.
    /// </remarks>
    public static string? Build(string promptText, IReadOnlyList<string> toolSchemas, bool allowDirective, bool hasToolMessage = false, int priorToolResults = 0)
    {
        var script = allowDirective ? TryReadDirective(promptText) : null;
        var hasToolResult = hasToolMessage || promptText.Contains(ToolResultMarker, StringComparison.Ordinal);

        if (hasToolResult && script?.Repeat != true)
        {
            return null;
        }

        string name;
        string argumentsJson;
        if (script is not null)
        {
            name = script.Name;
            argumentsJson = script.ArgumentsJson;
        }
        else
        {
            var first = TryReadFirstTool(toolSchemas);
            if (first is null)
            {
                return null;
            }

            (name, argumentsJson) = first.Value;
        }

        var call = new JsonArray(new JsonObject
        {
            ["id"] = $"fake-call-{priorToolResults + 1}",
            ["name"] = name,
            ["argumentsJson"] = argumentsJson
        });
        return call.ToJsonString();
    }

    /// <summary>Reads a <c>FAKE_TOOL_CALL:</c> directive line out of the prompt, if there is a valid one.</summary>
    /// <param name="promptText">The prompt text.</param>
    /// <returns>The scripted call, or null.</returns>
    private static ScriptedCall? TryReadDirective(string promptText)
    {
        var start = promptText.IndexOf(Directive, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        var lineEnd = promptText.IndexOf('\n', start);
        var json = promptText[(start + Directive.Length)..(lineEnd < 0 ? promptText.Length : lineEnd)].Trim();
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var name = root.GetProperty("name").GetString() ?? string.Empty;
            var arguments = root.TryGetProperty("arguments", out var a) ? a.GetRawText() : "{}";
            var repeat = root.TryGetProperty("repeat", out var r) && r.ValueKind == JsonValueKind.True;
            return new ScriptedCall(name, arguments, repeat);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Builds a call to the first offered tool, filling each required property with a placeholder of its declared type.</summary>
    /// <param name="toolSchemas">The offered tool schemas.</param>
    /// <returns>The tool name and arguments JSON, or null when no schema carries a name.</returns>
    private static (string Name, string ArgumentsJson)? TryReadFirstTool(IReadOnlyList<string> toolSchemas)
    {
        try
        {
            var schema = JsonNode.Parse(toolSchemas[0])?.AsObject();
            var name = schema?["name"]?.GetValue<string>();
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            var arguments = new JsonObject();
            var inputSchema = schema?["input_schema"]?.AsObject();
            var properties = inputSchema?["properties"]?.AsObject();
            if (inputSchema?["required"] is JsonArray required && properties is not null)
            {
                foreach (var requiredName in required.Select(n => n?.GetValue<string>()).Where(n => n is not null))
                {
                    var type = properties[requiredName!]?["type"]?.GetValue<string>();
                    arguments[requiredName!] = type switch
                    {
                        "integer" or "number" => 1,
                        "boolean" => true,
                        _ => "sample"
                    };
                }
            }

            return (name, arguments.ToJsonString());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>One scripted call read from a directive line.</summary>
    /// <param name="Name">The tool name to call (may be outside the offered tools on purpose).</param>
    /// <param name="ArgumentsJson">The arguments object, as raw JSON text.</param>
    /// <param name="Repeat">Whether to keep calling after a tool result has been seen.</param>
    private sealed record ScriptedCall(string Name, string ArgumentsJson, bool Repeat);
}
