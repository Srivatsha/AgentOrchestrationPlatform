// File: ToolRunNodeOptions.cs
// Strongly-typed view over a "tool.run" GraphNode's Properties bag. Property names are PascalCase like every other node type here:
//   ToolId         - the tool the node pins (literal GUID, config, never bindable)
//   ToolVersionId  - the exact tool version the node pins (literal GUID, config, never bindable)
//   Arguments      - the tool's input values. By the time the executor runs, the orchestrator has evaluated the authored
//                    "name = value" lines (and their bindings) into ONE JSON object text; empty means no arguments.
//   MaxRecords     - optional lower cap on the records returned (1 to 1,000, config, never bindable)
// The tenant is never read from node properties.

using System.Globalization;
using System.Text.Json;
using AgentPlatform.AgentToolkit.Application.Definitions;

namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>The configuration of one tool.run node.</summary>
public sealed class ToolRunNodeOptions
{
    /// <summary>The tool the node pins.</summary>
    public Guid ToolId { get; init; }

    /// <summary>The exact tool version the node pins.</summary>
    public Guid ToolVersionId { get; init; }

    /// <summary>The arguments as a JSON object text ("{}" when the node sets none).</summary>
    public string ArgumentsJson { get; init; } = "{}";

    /// <summary>The node's own record cap (never above the platform hard cap), or null for the tool's and the connection's cap alone.</summary>
    public int? MaxRecords { get; init; }

    /// <summary>
    /// Reads the options from a node's properties.
    /// </summary>
    /// <param name="properties">The node's (already binding-resolved) properties.</param>
    /// <returns>The options.</returns>
    /// <exception cref="InvalidOperationException">Thrown when ToolId or ToolVersionId is missing or not a literal GUID, when Arguments is not a JSON object, or when MaxRecords is not a whole number from 1 to 1,000.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Require ToolId and ToolVersionId, both parsed as GUIDs; a binding or the word latest is a configuration error.
    /// 2. Arguments, when present, must already be a JSON object (the orchestrator evaluated the lines); anything else means it was not resolved and is refused.
    /// 3. MaxRecords, when present, must be a whole number from 1 to <see cref="ResultLimits.HardCap"/>.
    /// </remarks>
    public static ToolRunNodeOptions FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        if (!properties.TryGetValue("ToolId", out var toolText) || !Guid.TryParse(toolText, out var toolId))
        {
            throw new InvalidOperationException("A 'tool.run' node must pin a 'ToolId' (a GUID).");
        }

        if (!properties.TryGetValue("ToolVersionId", out var versionText) || !Guid.TryParse(versionText, out var versionId))
        {
            throw new InvalidOperationException("A 'tool.run' node must pin an exact 'ToolVersionId' (a GUID); 'latest' is not resolved.");
        }

        var argumentsJson = "{}";
        if (properties.TryGetValue("Arguments", out var arguments) && !string.IsNullOrWhiteSpace(arguments))
        {
            try
            {
                using var document = JsonDocument.Parse(arguments, new JsonDocumentOptions { MaxDepth = 16 });
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidOperationException("The 'Arguments' of a 'tool.run' node must resolve to a JSON object.");
                }
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("The 'Arguments' of a 'tool.run' node must resolve to a JSON object.");
            }

            argumentsJson = arguments;
        }

        int? maxRecords = null;
        if (properties.TryGetValue("MaxRecords", out var maxText) && !string.IsNullOrWhiteSpace(maxText))
        {
            if (!int.TryParse(maxText, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 1 || parsed > ResultLimits.HardCap)
            {
                throw new InvalidOperationException($"The 'MaxRecords' of a 'tool.run' node must be a whole number from 1 to {ResultLimits.HardCap}.");
            }

            maxRecords = parsed;
        }

        return new ToolRunNodeOptions { ToolId = toolId, ToolVersionId = versionId, ArgumentsJson = argumentsJson, MaxRecords = maxRecords };
    }
}
