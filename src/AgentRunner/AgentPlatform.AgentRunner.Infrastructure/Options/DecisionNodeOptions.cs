// File: DecisionNodeOptions.cs
// Strongly-typed view over a "decision" GraphNode's Properties bag - both of the sample workflow's
// decision nodes ("Data valid?", "Approved?") share this one node type and executor, configured
// differently. See Application/Services/DecisionNodeExecutorSupport.cs for the pure evaluation
// logic this options type merely parses configuration for.
namespace AgentPlatform.AgentRunner.Infrastructure.Options;

using AgentPlatform.AgentRunner.Application.Bindings;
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
    /// build-calculate-step: the "Another value from the run" binding (for example <c>{{nodes.calc.output.variance}}</c>) to compare the field against INSTEAD of the fixed
    /// <see cref="ExpectedValue"/>; null for a decision that compares against a fixed value (every decision that existed before this option).
    /// </summary>
    public string? CompareWithBinding { get; init; }

    /// <summary>The raw JSON the orchestrator resolved <see cref="CompareWithBinding"/> to (the "CompareWithResolved" property); null in fixed-value mode.</summary>
    public string? CompareWithResolvedJson { get; init; }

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

        // build-calculate-step: a decision may compare against another value from the run ("CompareWithBinding", resolved by the orchestrator into "CompareWithResolved") instead of a fixed ExpectedValue.
        var compareWithBinding = properties.TryGetValue("CompareWithBinding", out var binding) && !string.IsNullOrWhiteSpace(binding) ? binding : null;
        string? compareWithResolved = null;
        if (compareWithBinding is not null)
        {
            // Security review S5: the resolved value is only used when CompareWithBinding is exactly one binding (the orchestrator, which alone writes CompareWithResolved, resolves it
            // only then, and removes any authored CompareWithResolved). Precedence (QA Q9): when both ExpectedValue and CompareWithBinding are set, the binding wins and ExpectedValue is ignored.
            if (!BindingTemplate.TryParse(compareWithBinding.Trim(), out var compareTemplate, out _) || !compareTemplate.IsSingleReference
                || !properties.TryGetValue("CompareWithResolved", out compareWithResolved) || string.IsNullOrWhiteSpace(compareWithResolved))
            {
                throw new InvalidOperationException("A 'decision' node's 'CompareWithBinding' must be exactly one binding, such as {{nodes.step.output.value}}, resolved before the node runs.");
            }
        }

        string? expectedValue = null;
        if (compareWithBinding is null && (!properties.TryGetValue("ExpectedValue", out expectedValue) || expectedValue is null))
        {
            throw new InvalidOperationException("A 'decision' node must configure an 'ExpectedValue' property.");
        }

        var operatorText = properties.TryGetValue("Operator", out var op) ? op : nameof(DecisionComparisonOperator.Equals);
        if (!Enum.TryParse<DecisionComparisonOperator>(operatorText, ignoreCase: true, out var parsedOperator))
        {
            throw new InvalidOperationException($"A 'decision' node's 'Operator' property ('{operatorText}') is not a recognized comparison.");
        }

        return new DecisionNodeOptions
        {
            Field = field,
            ComparisonOperator = parsedOperator,
            ExpectedValue = expectedValue ?? string.Empty,
            CompareWithBinding = compareWithBinding,
            CompareWithResolvedJson = compareWithResolved
        };
    }
}
