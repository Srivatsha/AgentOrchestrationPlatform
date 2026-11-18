// File: ControlFlowNodeOptions.cs
// Property-bag parsers for the orchestrator-handled node types (wait.timer, loop.foreach,
// workflow.call). Same pattern as ToolkitActionNodeOptions: a static FromProperties that throws
// InvalidOperationException with an author-readable message, which the orchestrator converts to a
// Failed(Validation) NodeResult rather than crashing the run.

using System.Globalization;

namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>Configuration of a <c>wait.timer</c> node.</summary>
public sealed class WaitNodeOptions
{
    /// <summary>Longest wait a node may request (7 days) - a durable timer is cheap, but an unbounded one is almost certainly a typo.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromDays(7);

    /// <summary>How long to wait.</summary>
    public required TimeSpan Duration { get; init; }

    /// <summary>
    /// Parses <c>Duration</c> (a positive number) and <c>Unit</c> (seconds|minutes|hours|days, default seconds).
    /// </summary>
    /// <param name="properties">The node's property bag.</param>
    /// <exception cref="InvalidOperationException">Duration is missing, non-numeric, non-positive, or longer than <see cref="MaxDuration"/>; or Unit is unknown.</exception>
    public static WaitNodeOptions FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        if (!properties.TryGetValue("Duration", out var raw)
            || !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount)
            || amount <= 0
            || double.IsInfinity(amount))
        {
            throw new InvalidOperationException("A 'wait.timer' node must configure a positive numeric 'Duration'.");
        }

        var unit = properties.TryGetValue("Unit", out var unitText) && !string.IsNullOrWhiteSpace(unitText) ? unitText.Trim().ToLowerInvariant() : "seconds";
        var duration = unit switch
        {
            "seconds" => TimeSpan.FromSeconds(amount),
            "minutes" => TimeSpan.FromMinutes(amount),
            "hours" => TimeSpan.FromHours(amount),
            "days" => TimeSpan.FromDays(amount),
            _ => throw new InvalidOperationException($"A 'wait.timer' node's 'Unit' must be seconds, minutes, hours or days, but was '{unitText}'.")
        };

        if (duration > MaxDuration)
        {
            throw new InvalidOperationException($"A 'wait.timer' node may wait at most {MaxDuration.TotalDays} days.");
        }

        return new WaitNodeOptions { Duration = duration };
    }
}

/// <summary>Configuration of a <c>loop.foreach</c> node.</summary>
public sealed class ForEachNodeOptions
{
    /// <summary>Default cap on items when <c>MaxItems</c> is not configured.</summary>
    public const int DefaultMaxItems = 50;

    /// <summary>Absolute ceiling on <c>MaxItems</c> regardless of what the graph asks for.</summary>
    public const int MaxItemsCeiling = 500;

    /// <summary>Where the collection comes from: <c>previous</c> (the preceding node's output) or <c>input</c> (the run's input payload).</summary>
    public string Source { get; init; } = "previous";

    /// <summary>Dotted path to the array inside the source document; empty means the document root.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>Maximum number of items; a larger collection FAILS the node rather than being silently truncated.</summary>
    public int MaxItems { get; init; } = DefaultMaxItems;

    /// <summary>Parses and validates the property bag.</summary>
    /// <param name="properties">The node's property bag.</param>
    /// <exception cref="InvalidOperationException">Source is not previous|input, or MaxItems is not an integer in 1..<see cref="MaxItemsCeiling"/>.</exception>
    public static ForEachNodeOptions FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        var source = properties.TryGetValue("Source", out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim().ToLowerInvariant() : "previous";
        if (source is not ("previous" or "input"))
        {
            throw new InvalidOperationException($"A 'loop.foreach' node's 'Source' must be 'previous' or 'input', but was '{s}'.");
        }

        var maxItems = DefaultMaxItems;
        if (properties.TryGetValue("MaxItems", out var rawMax) && !string.IsNullOrWhiteSpace(rawMax))
        {
            if (!int.TryParse(rawMax.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out maxItems) || maxItems < 1 || maxItems > MaxItemsCeiling)
            {
                throw new InvalidOperationException($"A 'loop.foreach' node's 'MaxItems' must be an integer between 1 and {MaxItemsCeiling}, but was '{rawMax}'.");
            }
        }

        return new ForEachNodeOptions
        {
            Source = source,
            Path = properties.TryGetValue("Path", out var path) ? path.Trim() : string.Empty,
            MaxItems = maxItems
        };
    }
}

/// <summary>Configuration of a <c>workflow.call</c> node.</summary>
public sealed class SubWorkflowNodeOptions
{
    /// <summary>The workflow definition to call (its currently promoted version runs).</summary>
    public required Guid TargetWorkflowId { get; init; }

    /// <summary>Parses and validates the property bag.</summary>
    /// <param name="properties">The node's property bag.</param>
    /// <exception cref="InvalidOperationException">TargetWorkflowId is missing or not a GUID.</exception>
    public static SubWorkflowNodeOptions FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        if (!properties.TryGetValue("TargetWorkflowId", out var raw) || !Guid.TryParse(raw?.Trim(), out var id) || id == Guid.Empty)
        {
            throw new InvalidOperationException("A 'workflow.call' node must configure 'TargetWorkflowId' as a workflow id (GUID).");
        }

        return new SubWorkflowNodeOptions { TargetWorkflowId = id };
    }
}
