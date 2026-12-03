// File: RouterContract.cs
// The shared, pure rules of the Router step ("agent.router", queue step 17.1a, ADR 0007 section 6). One class so the Workflow Registry (publish and validate), the
// Agent Runner (the router activity) and the tests judge the same facts, and Studio can mirror exactly these rules:
//   LINES      the drawn lines are workflow version data: a JSON array in the node's "Lines" property, each { edgeId, name, description }, plus "FallbackLine" (a line name).
//              Nothing in this file is a list of line names; the only fixed things are the bounds that protect the platform (name pattern, lengths, at most 50 lines).
//   SHAPE      the agent that decides must fit the Classifier / Router contract of ADR 0002 (starter template row 4): an input with "item" and "categories", an output with
//              "category" and "reason", no other required field, and no tools.
//   SCHEMA     the schema the model must answer with is BUILT here from the drawn lines: category is an enum of the line names, reason is bounded text. It replaces the
//              agent's own output schema for this step only, so a line the author never drew can never be chosen.
// Nothing here reads a clock, a file or the environment; the same input always gives the same answer, so it is safe to call from validation and from an activity.
// Reason text is model output and therefore untrusted: Sanitize bounds it and strips control characters before anything stores or shows it.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentPlatform.AgentContracts;

/// <summary>One drawn line of a Router step.</summary>
/// <param name="EdgeId">The id of the outgoing edge the line is drawn on (the graph edge the run follows when this line is taken).</param>
/// <param name="Name">The short name the model answers with; also the label on the canvas.</param>
/// <param name="Description">What belongs on this line, written for the model.</param>
public sealed record RouterLine(string EdgeId, string Name, string Description);

/// <summary>One problem with a Router step's own properties.</summary>
/// <param name="Code">A stable code, for example ROUTER_FALLBACK_MISSING.</param>
/// <param name="Message">A plain sentence naming the problem (never a value the model produced).</param>
public sealed record RouterProblem(string Code, string Message);

/// <summary>The lines and fallback of one Router step after parsing, with every problem found.</summary>
/// <param name="Lines">The lines that parsed (possibly empty when the property is missing or malformed).</param>
/// <param name="FallbackLine">The fallback line's name as authored, or null when blank.</param>
/// <param name="Problems">Every problem found; empty when the step's lines are valid.</param>
public sealed record RouterLineSet(IReadOnlyList<RouterLine> Lines, string? FallbackLine, IReadOnlyList<RouterProblem> Problems)
{
    /// <summary>True when no problem was found.</summary>
    public bool IsValid => Problems.Count == 0;

    /// <summary>The line the author marked as the fallback, or null when none matches.</summary>
    public RouterLine? Fallback => FallbackLine is null ? null : Lines.FirstOrDefault(l => string.Equals(l.Name, FallbackLine, StringComparison.Ordinal));

    /// <summary>Finds a line by its exact name.</summary>
    /// <param name="name">The line name.</param>
    /// <returns>The line, or null.</returns>
    public RouterLine? Find(string? name) => name is null ? null : Lines.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.Ordinal));
}

/// <summary>The shared pure rules of the Router step.</summary>
public static class RouterContract
{
    /// <summary>The node type key of the Router step.</summary>
    public const string NodeType = "agent.router";

    /// <summary>The node property holding the drawn lines (a JSON array).</summary>
    public const string LinesKey = "Lines";

    /// <summary>The node property holding the fallback line's name.</summary>
    public const string FallbackKey = "FallbackLine";

    /// <summary>Longest line name; the same pattern as a Classifier / Router category id.</summary>
    public const int MaxNameLength = 64;

    /// <summary>Longest line description (the Classifier / Router input allows 1000).</summary>
    public const int MaxDescriptionLength = 1000;

    /// <summary>Most lines one Router may draw (the Classifier / Router input allows 50 categories). Bounds the size of the schema and the prompt.</summary>
    public const int MaxLines = 50;

    /// <summary>Longest reason kept from the model. The model's own schema allows 1000; the stored copy is bounded again after cleaning.</summary>
    public const int MaxReasonLength = 1000;

    /// <summary>Largest Lines property accepted, in bytes (a bound on a hostile or accidental paste).</summary>
    public const int MaxLinesBytes = 128 * 1024;

    /// <summary>The cause recorded for the fallback when the model returned a choice. Never used for a model choice.</summary>
    public const string FallbackReason = "fallback";

    /// <summary>The line-name pattern, identical to the Classifier / Router category id pattern.</summary>
    public const string NamePattern = "^[A-Za-z0-9_.-]{1,64}$";

    /// <summary>The .NET form of <see cref="NamePattern"/>: the same pattern with an end-of-text anchor, because .NET "$" also matches before a trailing newline, so "invoice" followed by a newline would pass.</summary>
    private static readonly Regex NameRegex = new(NamePattern.Replace("$", "\\z",StringComparison.Ordinal), RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    /// <summary>Reads and validates the Router-owned properties of a node.</summary>
    /// <param name="properties">The node's Properties bag.</param>
    /// <returns>The parsed lines and fallback with every problem found; never throws.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A missing, oversized, non-JSON or non-array Lines is ROUTER_LINES_INVALID and nothing else can be judged.
    /// 2. Each element must be an object with a non-blank edgeId, a name matching <see cref="NamePattern"/> and a description of 1 to 1000 characters; names are unique (ordinal).
    /// 3. At least two lines (ROUTER_LINES_TOO_FEW) and at most <see cref="MaxLines"/> (ROUTER_LINES_TOO_MANY); each edge may carry one line only.
    /// 4. FallbackLine is required (ROUTER_FALLBACK_MISSING) and must name a drawn line (ROUTER_FALLBACK_UNKNOWN).
    /// </remarks>
    public static RouterLineSet Parse(IReadOnlyDictionary<string, string> properties)
    {
        var problems = new List<RouterProblem>();
        var lines = new List<RouterLine>();
        properties.TryGetValue(FallbackKey, out var fallbackText);
        var fallback = string.IsNullOrWhiteSpace(fallbackText) ? null : fallbackText.Trim();

        if (!properties.TryGetValue(LinesKey, out var linesText) || string.IsNullOrWhiteSpace(linesText))
        {
            problems.Add(new RouterProblem("ROUTER_LINES_INVALID", "The Router has no lines. Draw at least two lines and give each a name and a description."));
            return new RouterLineSet(lines, fallback, problems);
        }

        if (System.Text.Encoding.UTF8.GetByteCount(linesText) > MaxLinesBytes)
        {
            problems.Add(new RouterProblem("ROUTER_LINES_INVALID", "The Router's lines are too large."));
            return new RouterLineSet(lines, fallback, problems);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(linesText);
        }
        catch (JsonException)
        {
            problems.Add(new RouterProblem("ROUTER_LINES_INVALID", "The Router's lines are not valid. Each line needs an edge, a name and a description."));
            return new RouterLineSet(lines, fallback, problems);
        }

        var entryCount = 0;
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                problems.Add(new RouterProblem("ROUTER_LINES_INVALID", "The Router's lines are not valid. Each line needs an edge, a name and a description."));
                return new RouterLineSet(lines, fallback, problems);
            }

            entryCount = document.RootElement.GetArrayLength();

            var names = new HashSet<string>(StringComparer.Ordinal);
            var edges = new HashSet<string>(StringComparer.Ordinal);
            var position = 0;
            foreach (var element in document.RootElement.EnumerateArray())
            {
                position++;
                if (position > MaxLines)
                {
                    problems.Add(new RouterProblem("ROUTER_LINES_TOO_MANY", $"A Router can have at most {MaxLines} lines."));
                    break;
                }

                var edgeId = element.ValueKind == JsonValueKind.Object ? ReadText(element, "edgeId") : null;
                var name = element.ValueKind == JsonValueKind.Object ? ReadText(element, "name") : null;
                var description = element.ValueKind == JsonValueKind.Object ? ReadText(element, "description") : null;

                if (string.IsNullOrWhiteSpace(edgeId))
                {
                    problems.Add(new RouterProblem("ROUTER_LINES_INVALID", $"Line {position} is not drawn on an outgoing connection."));
                    continue;
                }

                if (!edges.Add(edgeId))
                {
                    problems.Add(new RouterProblem("ROUTER_LINES_INVALID", $"Line {position} shares its connection with another line."));
                }

                if (name is null || !NameRegex.IsMatch(name))
                {
                    problems.Add(new RouterProblem("ROUTER_LINE_NAME_INVALID", $"Line {position} needs a name of 1 to {MaxNameLength} letters, digits, dots, dashes or underscores."));
                    continue;
                }

                if (!names.Add(name))
                {
                    problems.Add(new RouterProblem("ROUTER_LINE_NAME_DUPLICATE", $"Two lines are named '{name}'. Each line needs its own name."));
                }

                if (string.IsNullOrWhiteSpace(description) || description.Length > MaxDescriptionLength)
                {
                    problems.Add(new RouterProblem("ROUTER_LINE_DESCRIPTION_MISSING", $"Line '{name}' needs a description of 1 to {MaxDescriptionLength} characters, so the agent knows what belongs on it."));
                    continue;
                }

                lines.Add(new RouterLine(edgeId, name, description));
            }
        }

        if (entryCount < 2)
        {
            problems.Add(new RouterProblem("ROUTER_LINES_TOO_FEW", "A Router needs at least two lines."));
        }

        if (fallback is null)
        {
            problems.Add(new RouterProblem("ROUTER_FALLBACK_MISSING", "A Router needs a fallback line: the line it takes when the agent cannot decide. Pick one of the lines."));
        }
        else if (!lines.Any(l => string.Equals(l.Name, fallback, StringComparison.Ordinal)))
        {
            problems.Add(new RouterProblem("ROUTER_FALLBACK_UNKNOWN", "The fallback line is not one of the lines drawn on this Router."));
        }

        return new RouterLineSet(lines, fallback, problems);
    }

    /// <summary>Checks that an agent version fits the Classifier / Router shape.</summary>
    /// <param name="inputSchemaJson">The version's input schema, or null.</param>
    /// <param name="outputSchemaJson">The version's output schema, or null.</param>
    /// <param name="toolCount">How many tools the version pins.</param>
    /// <returns>Null when the agent fits; otherwise a plain sentence saying why not.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Both schemas are required: a Router answers through a typed result, so an agent without schemas (the old text agents) cannot be a Router.
    /// 2. The input must declare "item" and "categories" and require nothing else.
    /// 3. The output must declare "category" and "reason" and require nothing beyond those and the optional "confidence".
    /// 4. The agent must pin no tools: a Router only chooses a line.
    /// </remarks>
    public static string? CheckAgentShape(string? inputSchemaJson, string? outputSchemaJson, int toolCount)
    {
        if (string.IsNullOrWhiteSpace(inputSchemaJson) || string.IsNullOrWhiteSpace(outputSchemaJson))
        {
            return "This agent has no input and output schema. A Router needs an agent built for classifying, such as one made from the Classifier / Router template.";
        }

        var inputProblem = CheckSchema(inputSchemaJson, new[] { "item", "categories" }, new[] { "item", "categories" }, "input");
        if (inputProblem is not null)
        {
            return inputProblem;
        }

        var outputProblem = CheckSchema(outputSchemaJson, new[] { "category", "reason" }, new[] { "category", "reason", "confidence" }, "output");
        if (outputProblem is not null)
        {
            return outputProblem;
        }

        return toolCount > 0 ? "This agent uses tools. A Router only chooses a line, so pick an agent without tools." : null;
    }

    /// <summary>Builds the input the router agent receives: the item and the drawn lines as categories.</summary>
    /// <param name="itemJson">The item as JSON text (a JSON value) or plain text (kept as a string).</param>
    /// <param name="lines">The drawn lines.</param>
    /// <returns>The JSON object <c>{ item, categories: [{ id, description }] }</c> in the Classifier / Router input shape.</returns>
    /// <remarks>Steps: parse the item as JSON when it is, otherwise keep it as text; add one category per line in drawn order, with the line name as its id.</remarks>
    public static string BuildInput(string itemJson, IReadOnlyList<RouterLine> lines)
    {
        JsonNode? item;
        try
        {
            item = JsonNode.Parse(itemJson);
        }
        catch (JsonException)
        {
            item = JsonValue.Create(itemJson);
        }

        var categories = new JsonArray();
        foreach (var line in lines)
        {
            categories.Add(new JsonObject { ["id"] = line.Name, ["description"] = line.Description });
        }

        return new JsonObject { ["item"] = item, ["categories"] = categories }.ToJsonString();
    }

    /// <summary>Builds the schema the model must answer with, from the drawn lines only.</summary>
    /// <param name="lines">The drawn lines.</param>
    /// <returns>A JSON Schema text: category is an enum of the line names, reason is 1 to 1000 characters, confidence is an optional number from 0 to 1, nothing else is allowed.</returns>
    /// <remarks>Steps: write the enum from the lines in drawn order (never from a code list), require category and reason, and close the object.</remarks>
    public static string BuildOutputSchema(IReadOnlyList<RouterLine> lines)
    {
        var names = new JsonArray();
        foreach (var line in lines)
        {
            names.Add(line.Name);
        }

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["category"] = new JsonObject { ["type"] = "string", ["enum"] = names, ["description"] = "The name of exactly one line, copied exactly." },
                ["reason"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = MaxReasonLength, ["description"] = "One or two plain sentences saying why that line fits." },
                ["confidence"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1, ["description"] = "Optional model-reported estimate." },
            },
            ["required"] = new JsonArray("category", "reason"),
            ["additionalProperties"] = false,
        };
        return schema.ToJsonString();
    }

    /// <summary>Cleans a model-written reason so it is safe to store and show.</summary>
    /// <param name="reason">The raw reason (untrusted model output), or null.</param>
    /// <returns>The reason with control, format (bidi, zero-width), line and paragraph separator characters replaced by spaces, whitespace collapsed, trimmed and cut at <see cref="MaxReasonLength"/> characters; empty when there was none.</returns>
    /// <remarks>Steps: replace every control character with a space, collapse runs of whitespace, trim, then cut.</remarks>
    public static string Sanitize(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return string.Empty;
        }

        var chars = reason.Select(c => IsUnsafe(c) ? ' ' : c).ToArray();
        var collapsed = string.Join(' ', new string(chars).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return Cut(collapsed);
    }

    /// <summary>Cuts text to <see cref="MaxReasonLength"/> characters without splitting a surrogate pair.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The text, at most <see cref="MaxReasonLength"/> characters.</returns>
    public static string Cut(string text)
    {
        if (text.Length <= MaxReasonLength)
        {
            return text;
        }

        var end = char.IsHighSurrogate(text[MaxReasonLength - 1]) ? MaxReasonLength - 1 : MaxReasonLength;
        return text[..end];
    }

    /// <summary>True for a character that must not reach storage or the screen: control, Unicode Format (bidi overrides and isolates, zero-width, BOM), line and paragraph separators.</summary>
    private static bool IsUnsafe(char c) =>
        char.IsControl(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format
            or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator;

    /// <summary>Checks one agent schema: an object that declares the wanted properties and requires only the allowed ones.</summary>
    private static string? CheckSchema(string schemaJson, string[] mustDeclare, string[] mayRequire, string which)
    {
        try
        {
            using var document = JsonDocument.Parse(schemaJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
            {
                return $"This agent's {which} is not an object with properties, so it is not a Classifier / Router agent.";
            }

            foreach (var name in mustDeclare)
            {
                if (!properties.TryGetProperty(name, out _))
                {
                    return $"This agent's {which} does not have a '{name}' field, so it does not fit a Router. Use an agent made from the Classifier / Router template.";
                }
            }

            if (root.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in required.EnumerateArray())
                {
                    var field = entry.ValueKind == JsonValueKind.String ? entry.GetString() : null;
                    if (field is null || !mayRequire.Contains(field, StringComparer.Ordinal))
                    {
                        return $"This agent's {which} requires a field ('{field}') a Router cannot supply, so it does not fit a Router.";
                    }
                }
            }

            return null;
        }
        catch (JsonException)
        {
            return $"This agent's {which} schema cannot be read.";
        }
    }

    /// <summary>Reads a string property of a JSON object, or null when absent or not text.</summary>
    private static string? ReadText(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
