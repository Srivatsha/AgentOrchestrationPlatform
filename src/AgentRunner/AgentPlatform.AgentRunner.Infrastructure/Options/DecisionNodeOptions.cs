// File: DecisionNodeOptions.cs
// Strongly-typed view over a "decision" GraphNode's Properties bag - both of the sample workflow's
// decision nodes ("Data valid?", "Approved?") share this one node type and executor, configured
// differently. See Application/Services/DecisionNodeExecutorSupport.cs for the pure evaluation
// logic this options type merely parses configuration for.
namespace AgentPlatform.AgentRunner.Infrastructure.Options;

using AgentPlatform.AgentRunner.Application.Services;

/// <summary>Parses a <c>"decision"</c> node's <c>Properties</c> into strongly-typed fields.</summary>
public sealed class DecisionNodeOptions
{
    /// <summary>The JSON property name to read from the preceding node's output payload.</summary>
    public required string Field { get; init; }

    /// <summary>Which comparison to apply.</summary>
    public required DecisionComparisonOperator ComparisonOperator { get; init; }

    /// <summary>The configured value to compare the read field against.</summary>
    public required string ExpectedValue { get; init; }

    /// <summary>
    /// Parses a <c>decision</c> node's <c>Properties</c> bag into a validated options instance.
    /// </summary>
    /// <param name="properties">The node's raw configuration.</param>
    /// <returns>The parsed options.</returns>
    /// <exception cref="InvalidOperationException">Thrown when a required property is missing or malformed.</exception>
    public static DecisionNodeOptions FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        if (!properties.TryGetValue("Field", out var field) || string.IsNullOrWhiteSpace(field))
        {
            throw new InvalidOperationException("A 'decision' node must configure a non-empty 'Field' property.");
        }

        if (!properties.TryGetValue("ExpectedValue", out var expectedValue) || expectedValue is null)
        {
            throw new InvalidOperationException("A 'decision' node must configure an 'ExpectedValue' property.");
        }

        var operatorText = properties.TryGetValue("Operator", out var op) ? op : nameof(DecisionComparisonOperator.Equals);
        if (!Enum.TryParse<DecisionComparisonOperator>(operatorText, ignoreCase: true, out var parsedOperator))
        {
            throw new InvalidOperationException($"A 'decision' node's 'Operator' property ('{operatorText}') is not a recognized comparison.");
        }

        return new DecisionNodeOptions { Field = field, ComparisonOperator = parsedOperator, ExpectedValue = expectedValue };
    }
}
