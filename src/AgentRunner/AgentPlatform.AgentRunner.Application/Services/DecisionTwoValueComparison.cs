// File: DecisionTwoValueComparison.cs
// The Decision step's "compare two values" mode (build-calculate-step): the compare-with value is another value from the run (a binding, resolved by the orchestrator into
// "CompareWithResolved") instead of the fixed ExpectedValue text. Kept in its own file, apart from DecisionNodeExecutorSupport, so the existing fixed-value path is untouched.
//
// BOTH SIDES GO THROUGH THE ENGINE'S ComparisonRules (Expressions.Domain.ValueComparer), so numbers compare numerically and exactly ("12.50" from a CSV equals 12.5):
//   * JSON numbers, strings, booleans become engine values (a string is text; it is never parsed as an expression).
//   * The Decision's historical rules are kept through the comparer's two options: text equality and order ignore case (Equals has always been case-insensitive), and a number
//     may be compared with text that is a plain decimal number.
//   * Equals and NotEquals between values that still cannot be compared (a boolean with the text "true", an object) fall back to the old rule: the values' text, ignoring case.
//   * An ordering comparison (> >= < <=) between values that cannot be compared is a failure naming the reason, never a silent yes or no.
// A failure message names the reason only, never a value.

using System.Text.Json;
using AgentPlatform.Expressions.Domain;

namespace AgentPlatform.AgentRunner.Application.Services;

/// <summary>The outcome of comparing two values in a decision.</summary>
/// <param name="Ok">True when the comparison could be made.</param>
/// <param name="Matched">The answer: true is the "yes" branch (valid only when Ok).</param>
/// <param name="Message">When not Ok, a plain message naming the reason (never a value).</param>
public readonly record struct DecisionTwoValueResult(bool Ok, bool Matched, string? Message);

/// <summary>Pure evaluation of a two-value decision.</summary>
public static class DecisionTwoValueComparison
{
    /// <summary>Compares the field read from the preceding output with the other value.</summary>
    /// <param name="previousOutputPayloadJson">The preceding node's output JSON (or the synthetic one a bound Field produces).</param>
    /// <param name="fieldName">The property to read.</param>
    /// <param name="comparisonOperator">Which comparison to apply.</param>
    /// <param name="compareWithJson">The other value, as the raw JSON the binding resolved to.</param>
    /// <returns>The answer, or a failure with a plain message.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the field from the preceding output (a blank output, invalid JSON or a missing field is a failure).
    /// 2. Convert both sides to engine values (null, an object, or an out-of-range number is a failure naming which side).
    /// 3. Compare with the shared ValueComparer (ignore case, numeric text allowed).
    /// 4. For Equals and NotEquals that could not be compared, fall back to the text of both values, ignoring case; for an ordering comparison, fail.
    /// </remarks>
    public static DecisionTwoValueResult Evaluate(string? previousOutputPayloadJson, string fieldName, DecisionComparisonOperator comparisonOperator, string compareWithJson)
    {
        if (string.IsNullOrWhiteSpace(previousOutputPayloadJson))
        {
            return Fail("the preceding node produced no output payload to read the field from.");
        }

        JsonElement fieldElement;
        try
        {
            using var document = JsonDocument.Parse(previousOutputPayloadJson);
            if (!document.RootElement.TryGetProperty(fieldName, out fieldElement))
            {
                return Fail("the preceding node's output does not contain the field to compare.");
            }

            fieldElement = fieldElement.Clone();
        }
        catch (JsonException)
        {
            return Fail("the preceding node's output is not valid JSON.");
        }

        var left = JsonValues.FromJson(fieldElement.GetRawText());
        if (left.Value is null)
        {
            return Fail("the field to compare " + ReasonCodes.Describe(left.ErrorCode ?? ReasonCodes.MissingValue) + ".");
        }

        var right = JsonValues.FromJson(compareWithJson);
        if (right.Value is null)
        {
            return Fail("the other value " + ReasonCodes.Describe(right.ErrorCode ?? ReasonCodes.MissingValue) + ".");
        }

        var op = comparisonOperator switch
        {
            DecisionComparisonOperator.Equals => CompareOp.Eq,
            DecisionComparisonOperator.NotEquals => CompareOp.Ne,
            DecisionComparisonOperator.GreaterThan => CompareOp.Gt,
            DecisionComparisonOperator.GreaterThanOrEqual => CompareOp.Ge,
            DecisionComparisonOperator.LessThan => CompareOp.Lt,
            _ => CompareOp.Le
        };

        var result = ValueComparer.Compare(left.Value, right.Value, op, new CompareOptions(IgnoreCase: true, CoerceNumericText: true));
        if (result.Ok)
        {
            return new DecisionTwoValueResult(true, result.Value, null);
        }

        if (op is CompareOp.Eq or CompareOp.Ne)
        {
            var same = string.Equals(Render(fieldElement), Render(RightElement(compareWithJson)), StringComparison.OrdinalIgnoreCase);
            return new DecisionTwoValueResult(true, op == CompareOp.Eq ? same : !same, null);
        }

        return Fail($"the two values cannot be compared with {comparisonOperator}: they are not both numbers, both dates or both text.");
    }

    private static DecisionTwoValueResult Fail(string reason) => new(false, false, "Decision cannot compare two values: " + reason);

    private static JsonElement RightElement(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static string Render(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString() ?? string.Empty,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => element.GetRawText()
    };
}
