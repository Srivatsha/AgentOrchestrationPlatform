// File: SafeYamlReader.cs
// Reads a YAML document into a JsonNode tree for the import parsers (build-connector-framework, D12, C14) with the limits the threat model
// requires: anchors and aliases are refused (an alias bomb cannot expand, IMPORT_YAML_ALIASES_NOT_SUPPORTED), custom tags are refused,
// the node count is at most 200,000 and the nesting depth at most 64, and only the first document is read. It uses YamlDotNet's low-level
// parser events, never its object deserializer, so no type is ever instantiated from the file and nothing is fetched or evaluated.
// Merge keys (<<) are treated as ordinary keys. JSON input is read with a depth limit of 64.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentToolkit.Application.Manifests;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace AgentPlatform.AgentToolkit.Infrastructure.Import;

/// <summary>Bounded YAML and JSON reader that produces a <see cref="JsonNode"/>.</summary>
internal static class SafeYamlReader
{
    private const int MaxNodes = 200_000;
    private const int MaxDepth = 64;

    /// <summary>The only tags accepted: the YAML core schema ones. Anything else (including a !! shorthand for a language type) is refused.</summary>
    private static readonly HashSet<string> DefaultTags = new(StringComparer.Ordinal)
    {
        "tag:yaml.org,2002:str", "tag:yaml.org,2002:int", "tag:yaml.org,2002:float", "tag:yaml.org,2002:bool",
        "tag:yaml.org,2002:null", "tag:yaml.org,2002:map", "tag:yaml.org,2002:seq",
    };

    /// <summary>Reads JSON (first non-space character { or [) or YAML text.</summary>
    /// <param name="content">The file text.</param>
    /// <returns>The document as a JSON tree.</returns>
    /// <exception cref="ImportRefusedException">When the text is not valid, too deep, too large or uses aliases or tags.</exception>
    /// <remarks>
    /// Steps:
    /// 1. A leading { or [ means JSON: parse with MaxDepth 64, then count the nodes and refuse more than 200,000 (IMPORT_TOO_COMPLEX), as for YAML (Q9).
    /// 2. Otherwise parse YAML events: refuse any alias, anchor or non-default tag, count nodes, track depth, read the first document only.
    /// </remarks>
    public static JsonNode Read(string content)
    {
        var trimmed = content.TrimStart();
        if (trimmed.Length > 0 && (trimmed[0] == '{' || trimmed[0] == '['))
        {
            try
            {
                var parsed = JsonNode.Parse(content, null, new JsonDocumentOptions { MaxDepth = MaxDepth })
                    ?? throw new ImportRefusedException("IMPORT_NOT_PARSEABLE", "The file is empty.");
                var counted = 0;
                CountNodes(parsed, ref counted);
                return parsed;
            }
            catch (JsonException)
            {
                throw new ImportRefusedException("IMPORT_NOT_PARSEABLE", "The file is not valid JSON within a nesting depth of 64.");
            }
        }

        try
        {
            var parser = new Parser(new StringReader(content));
            parser.Consume<StreamStart>();
            if (!parser.TryConsume<DocumentStart>(out _))
            {
                throw new ImportRefusedException("IMPORT_NOT_PARSEABLE", "The file is empty.");
            }

            var nodes = 0;
            var root = ReadNode(parser, 1, ref nodes);
            parser.Consume<DocumentEnd>();
            if (parser.Accept<DocumentStart>(out _))
            {
                throw new ImportRefusedException("IMPORT_YAML_MULTIPLE_DOCUMENTS", "Only one YAML document is supported.");
            }

            return root ?? throw new ImportRefusedException("IMPORT_NOT_PARSEABLE", "The file is empty.");
        }
        catch (YamlException)
        {
            throw new ImportRefusedException("IMPORT_NOT_PARSEABLE", "The file is not valid YAML.");
        }
    }

    /// <summary>Counts the nodes of a parsed JSON tree and refuses a tree over the node budget.</summary>
    /// <param name="node">The node (the depth is already bounded by the parser).</param>
    /// <param name="count">The running count.</param>
    /// <exception cref="ImportRefusedException">IMPORT_TOO_COMPLEX when the count passes the budget.</exception>
    private static void CountNodes(JsonNode? node, ref int count)
    {
        if (++count > MaxNodes)
        {
            throw new ImportRefusedException("IMPORT_TOO_COMPLEX", "The file is nested too deeply or has too many nodes.");
        }

        switch (node)
        {
            case JsonObject obj:
                foreach (var pair in obj)
                {
                    CountNodes(pair.Value, ref count);
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    CountNodes(item, ref count);
                }

                break;
        }
    }

    /// <summary>Reads one YAML node (scalar, mapping or sequence) recursively.</summary>
    private static JsonNode? ReadNode(IParser parser, int depth, ref int nodes)
    {
        if (depth > MaxDepth || ++nodes > MaxNodes)
        {
            throw new ImportRefusedException("IMPORT_TOO_COMPLEX", "The file is nested too deeply or has too many nodes.");
        }

        var current = parser.Current;
        switch (current)
        {
            case AnchorAlias:
                throw new ImportRefusedException("IMPORT_YAML_ALIASES_NOT_SUPPORTED", "YAML anchors and aliases are not supported.");
            case Scalar scalar:
                RejectAnchorOrTag(scalar.Anchor, scalar.Tag);
                parser.MoveNext();
                return ScalarToNode(scalar);
            case MappingStart mapping:
                RejectAnchorOrTag(mapping.Anchor, mapping.Tag);
                parser.MoveNext();
                var obj = new JsonObject();
                while (parser.Current is not MappingEnd)
                {
                    if (parser.Current is not Scalar key)
                    {
                        throw new ImportRefusedException(parser.Current is AnchorAlias ? "IMPORT_YAML_ALIASES_NOT_SUPPORTED" : "IMPORT_NOT_PARSEABLE", "A mapping key must be plain text.");
                    }

                    RejectAnchorOrTag(key.Anchor, key.Tag);
                    parser.MoveNext();
                    obj[key.Value] = ReadNode(parser, depth + 1, ref nodes);
                }

                parser.MoveNext();
                return obj;
            case SequenceStart sequence:
                RejectAnchorOrTag(sequence.Anchor, sequence.Tag);
                parser.MoveNext();
                var array = new JsonArray();
                while (parser.Current is not SequenceEnd)
                {
                    array.Add(ReadNode(parser, depth + 1, ref nodes));
                }

                parser.MoveNext();
                return array;
            default:
                throw new ImportRefusedException("IMPORT_NOT_PARSEABLE", "The file is not valid YAML.");
        }
    }

    /// <summary>Refuses an anchor or a custom tag on a node.</summary>
    private static void RejectAnchorOrTag(AnchorName anchor, TagName tag)
    {
        if (!anchor.IsEmpty)
        {
            throw new ImportRefusedException("IMPORT_YAML_ALIASES_NOT_SUPPORTED", "YAML anchors and aliases are not supported.");
        }

        if (!tag.IsEmpty && !DefaultTags.Contains(tag.Value))
        {
            throw new ImportRefusedException("IMPORT_YAML_TAGS_NOT_SUPPORTED", "Custom YAML tags are not supported.");
        }
    }

    /// <summary>Converts a scalar: quoted text stays text; plain null, booleans and numbers become JSON values.</summary>
    private static JsonNode? ScalarToNode(Scalar scalar)
    {
        var value = scalar.Value;
        if (scalar.Style != ScalarStyle.Plain)
        {
            return JsonValue.Create(value);
        }

        if (value is "null" or "~" or "")
        {
            return null;
        }

        if (value is "true" or "True" or "TRUE")
        {
            return JsonValue.Create(true);
        }

        if (value is "false" or "False" or "FALSE")
        {
            return JsonValue.Create(false);
        }

        if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
        {
            return JsonValue.Create(integer);
        }

        if (value.Length < 30 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
        {
            return JsonValue.Create(number);
        }

        return JsonValue.Create(value);
    }
}
