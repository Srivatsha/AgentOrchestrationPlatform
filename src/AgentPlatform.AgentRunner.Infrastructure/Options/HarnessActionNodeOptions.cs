// File: HarnessActionNodeOptions.cs
// Strongly-typed view over a "harness.turn" GraphNode's Properties bag - the sample workflow's
// "Validate" and "Fix / Transform" nodes (platform-flow-atlas.html §02) both use this SAME node
// type and executor, differing only in their own SystemInstructions/TaskInput configuration - the
// concrete demonstration of §7's OCP bullet ("new node types are added as new INodeExecutor
// implementations... the interpreter's core loop never changes") one level further: two DIFFERENT
// graph nodes reusing one executor via configuration alone, never a code change.
namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>Parses a <c>"harness.turn"</c> node's <c>Properties</c> into strongly-typed fields.</summary>
public sealed class HarnessActionNodeOptions
{
    /// <summary>The node's static system instructions for this turn sequence.</summary>
    public string SystemInstructions { get; init; } = string.Empty;

    /// <summary>
    /// The node's task input. When absent, falls back to the preceding node's
    /// <see cref="Application.Models.NodeContext.PreviousOutputPayloadJson"/> - lets a node like
    /// "Fix / Transform" operate on whatever "Validate" produced without re-declaring it.
    /// </summary>
    public string? TaskInput { get; init; }

    /// <summary>The routing hint <c>IModelRoutingPolicy</c> reads to pick a cheap-vs-frontier model. Default "classification".</summary>
    public string ComplexityHint { get; init; } = "classification";

    /// <summary>The model context window, in tokens, reserved for this turn sequence. Default 8000.</summary>
    public int MaxContextTokens { get; init; } = 8000;

    /// <summary>Tokens reserved for the model's own completion. Default 1000.</summary>
    public int ReservedForCompletionTokens { get; init; } = 1000;

    /// <summary>
    /// Parses a <c>harness.turn</c> node's <c>Properties</c> bag into a validated options instance.
    /// </summary>
    /// <param name="properties">The node's raw configuration.</param>
    /// <returns>The parsed options.</returns>
    public static HarnessActionNodeOptions FromProperties(IReadOnlyDictionary<string, string> properties) => new()
    {
        SystemInstructions = properties.TryGetValue("SystemInstructions", out var instructions) ? instructions : string.Empty,
        TaskInput = properties.TryGetValue("TaskInput", out var taskInput) ? taskInput : null,
        ComplexityHint = properties.TryGetValue("ComplexityHint", out var complexityHint) && !string.IsNullOrWhiteSpace(complexityHint) ? complexityHint : "classification",
        MaxContextTokens = properties.TryGetValue("MaxContextTokens", out var maxContext) && int.TryParse(maxContext, out var parsedMaxContext) ? parsedMaxContext : 8000,
        ReservedForCompletionTokens = properties.TryGetValue("ReservedForCompletionTokens", out var reserved) && int.TryParse(reserved, out var parsedReserved) ? parsedReserved : 1000
    };
}
