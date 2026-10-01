// File: DecisionNodeExecutorSupport.cs
// Shared, pure evaluation logic for every decision node in a graph (e.g. the sample workflow's
// "Data valid?" and "Approved?" nodes - platform-flow-atlas.html §02). Kept in Application, not
// duplicated inline inside Infrastructure's DecisionNodeExecutor, because it is pure data
// evaluation with no DTF/I-O dependency - the same reasoning GraphInterpreterService/
// EdgeConditionEvaluatorService already establish for keeping routing logic here. NodeOutcome.cs's
// own header names this file directly: "a two-way decision IS expressed as Succeeded ('yes') vs
// Failed ('no')" - this class is where that convention is actually applied, once, so every
// decision node in a graph is configuration (which field, which comparison, which expected value)
// rather than a new INodeExecutor implementation. This is what keeps decision nodes OCP-compliant:
// a workflow author adds a new decision node by configuring Properties, never by asking a
// developer to add a new executor type.

using System.Text.Json;

namespace AgentPlatform.AgentRunner.Application.Services;

/// <summary>The comparison a decision node applies to the field it reads.</summary>
public enum DecisionComparisonOperator
{
    /// <summary>Case-insensitive string equality between the read field and the configured value.</summary>
    Equals,

    /// <summary>Numeric greater-than-or-equal comparison between the read field and the configured value.</summary>
    GreaterThanOrEqual
}

/// <summary>
/// Pure, side-effect-free evaluation of one decision node's configured rule against the
/// immediately-preceding node's structured output.
/// </summary>
public static class DecisionNodeExecutorSupport
{
    /// <summary>
    /// Evaluates a decision node's configured rule against JSON output produced by the node that
    /// ran immediately before it.
    /// </summary>
    /// <param name="previousOutputPayloadJson">
    /// The preceding node's <c>NodeResult.OutputPayloadJson</c> (see <see cref="Models.NodeContext.PreviousOutputPayloadJson"/>) -
    /// a flat JSON object the configured <paramref name="fieldName"/> is read from.
    /// </param>
    /// <param name="fieldName">The JSON property name to read.</param>
    /// <param name="comparisonOperator">Which comparison to apply.</param>
    /// <param name="expectedValue">The configured value to compare the read field against.</param>
    /// <returns><c>true</c> ("yes"/OnSuccess) when the configured rule matches; otherwise <c>false</c> ("no"/OnFailure).</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when <paramref name="previousOutputPayloadJson"/> is null/blank, is not a well-formed
    /// flat JSON object, or does not contain <paramref name="fieldName"/> - a decision node with
    /// nothing to evaluate is a graph-authoring error worth surfacing loudly, never silently
    /// defaulting to either branch.
    /// </exception>
    /// <remarks>
    /// Steps:
    /// 1. Reject a missing/blank prior output outright - a decision node must always have
    ///    something upstream to evaluate.
    /// 2. Parse the JSON and locate the configured field, throwing if either step fails.
    /// 3. For <see cref="DecisionComparisonOperator.Equals"/>, render the field as a string
    ///    (numbers/booleans included) and compare case-insensitively to <paramref name="expectedValue"/>.
    /// 4. For <see cref="DecisionComparisonOperator.GreaterThanOrEqual"/>, parse both the field and
    ///    <paramref name="expectedValue"/> as numbers and compare numerically.
    /// </remarks>
    public static bool Evaluate(string? previousOutputPayloadJson, string fieldName, DecisionComparisonOperator comparisonOperator, string expectedValue)
    {
        if (string.IsNullOrWhiteSpace(previousOutputPayloadJson))
        {
            throw new InvalidOperationException(
                $"Decision node cannot evaluate field '{fieldName}': the preceding node produced no output payload.");
        }

        using var document = JsonDocument.Parse(previousOutputPayloadJson);
        if (!document.RootElement.TryGetProperty(fieldName, out var fieldElement))
        {
            throw new InvalidOperationException(
                $"Decision node cannot evaluate field '{fieldName}': the preceding node's output payload does not contain it.");
        }

        return comparisonOperator switch
        {
            DecisionComparisonOperator.Equals => string.Equals(RenderAsString(fieldElement), expectedValue, StringComparison.OrdinalIgnoreCase),
            DecisionComparisonOperator.GreaterThanOrEqual => ReadAsDouble(fieldElement) >= double.Parse(expectedValue),
            _ => throw new ArgumentOutOfRangeException(nameof(comparisonOperator), comparisonOperator, "Unhandled decision comparison operator.")
        };
    }

    /// <summary>Renders an arbitrary JSON scalar element as a string, for case-insensitive equality comparison.</summary>
    /// <param name="element">The JSON element to render.</param>
    /// <returns>The element's string, number, or boolean value rendered as text.</returns>
    private static string RenderAsString(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString() ?? string.Empty,
        JsonValueKind.Number => element.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => element.GetRawText()
    };

    /// <summary>Reads a JSON element as a number, for the <see cref="DecisionComparisonOperator.GreaterThanOrEqual"/> comparison.</summary>
    /// <param name="element">The JSON element to read.</param>
    /// <returns>The element's numeric value.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the element is not a JSON number.</exception>
    private static double ReadAsDouble(JsonElement element) => element.ValueKind == JsonValueKind.Number
        ? element.GetDouble()
        : throw new InvalidOperationException($"Expected a numeric field for a GreaterThanOrEqual comparison, but found '{element.ValueKind}'.");
}
