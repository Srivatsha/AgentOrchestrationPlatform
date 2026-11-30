// File: JsonValues.cs
// The bridge between JSON (what bindings carry and what a Calculate step outputs) and the engine's values. Reading: a JSON number becomes a number (exact, never
// a double), a string becomes TEXT (never parsed as an expression and never auto-converted to a date), true/false a boolean, an array of objects a list of
// rows (fields that are numbers, strings or booleans; null or nested fields are left out, so using one fails as a missing value), null is a missing value, and
// an object (or an array of non-objects) cannot be used as a value. Writing: an object of the named values, numbers as canonical JSON numbers, dates as ISO text.

using System.Text;
using System.Text.Json;

namespace AgentPlatform.Expressions.Domain;

/// <summary>Converts between JSON and expression values.</summary>
public static class JsonValues
{
    /// <summary>Turns the raw JSON of one resolved binding into a binding value.</summary>
    /// <param name="json">The binding's JSON (a number, string, boolean or array of row objects).</param>
    /// <returns>The value, or a failed binding carrying a reason code (MissingValue, TypeMismatch, NumberOutOfRange, ListTooLarge, TextTooLong, InvalidText).</returns>
    /// <remarks>
    /// Steps: parse the JSON (invalid JSON is TypeMismatch; a string or property name holding a lone UTF-16 surrogate, which System.Text.Json refuses to decode, is InvalidText); switch on its kind; a number goes through <see cref="DecimalMath.TryParse"/>; an array is limited to
    /// 10,000 rows, each row an object whose scalar fields become row values.
    /// </remarks>
    public static BindingValue FromJson(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                if (root.GetArrayLength() > ExpressionLimits.MaxListRows)
                {
                    return BindingValue.Failed(ReasonCodes.ListTooLarge);
                }

                var rows = new List<IReadOnlyDictionary<string, ExprValue>>(root.GetArrayLength());
                foreach (var element in root.EnumerateArray())
                {
                    if (element.ValueKind != JsonValueKind.Object)
                    {
                        return BindingValue.Failed(ReasonCodes.TypeMismatch);
                    }

                    var row = new Dictionary<string, ExprValue>(StringComparer.Ordinal);
                    foreach (var property in element.EnumerateObject())
                    {
                        var cell = Scalar(property.Value);
                        if (cell.ErrorCode is not null && cell.ErrorCode != ReasonCodes.MissingValue && cell.ErrorCode != ReasonCodes.TypeMismatch)
                        {
                            return cell;
                        }

                        if (cell.Value is not null)
                        {
                            row[property.Name] = cell.Value;
                        }
                    }

                    rows.Add(row);
                }

                return BindingValue.Of(ExprValue.FromList(rows));
            }

            return Scalar(root);
        }
        catch (JsonException)
        {
            return BindingValue.Failed(ReasonCodes.TypeMismatch);
        }
        catch (InvalidOperationException)
        {
            return BindingValue.Failed(ReasonCodes.InvalidText);
        }
    }

    /// <summary>Writes the named values of a Calculate step as one JSON object, in line order.</summary>
    /// <param name="values">The values.</param>
    /// <returns>The JSON object text.</returns>
    /// <remarks>Steps: write each name; numbers as raw canonical JSON numbers (exact), text as JSON strings, booleans as true/false, dates as ISO 8601 UTC text.</remarks>
    public static string ToJson(IEnumerable<NamedValue> values)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var named in values)
            {
                writer.WritePropertyName(named.Name);
                switch (named.Value.Type)
                {
                    case ExprType.Number:
                        writer.WriteRawValue(DecimalMath.ToCanonical(named.Value.NumberValue));
                        break;
                    case ExprType.Bool:
                        writer.WriteBooleanValue(named.Value.BoolValue);
                        break;
                    default:
                        writer.WriteStringValue(named.Value.ToCanonicalString());
                        break;
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Converts one JSON scalar to a binding value.</summary>
    /// <param name="element">The element.</param>
    /// <returns>The value, or a failed binding with a reason code.</returns>
    /// <remarks>Steps: numbers parse exactly (the raw text is limited to 400 characters by the parser); strings become text (limited in length; a lone surrogate is InvalidText); true/false become booleans; null is a missing value; objects and arrays are not scalars (TypeMismatch).</remarks>
    private static BindingValue Scalar(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                return DecimalMath.TryParse(element.GetRawText(), allowSignAndExponent: true, out var number)
                    ? BindingValue.Of(ExprValue.FromNumber(number))
                    : BindingValue.Failed(ReasonCodes.NumberOutOfRange);
            case JsonValueKind.String:
            {
                string text;
                try
                {
                    text = element.GetString() ?? string.Empty;
                }
                catch (InvalidOperationException)
                {
                    return BindingValue.Failed(ReasonCodes.InvalidText);
                }

                return text.Length > ExpressionLimits.MaxTextLength
                    ? BindingValue.Failed(ReasonCodes.TextTooLong)
                    : BindingValue.Of(ExprValue.FromText(text));
            }

            case JsonValueKind.True:
                return BindingValue.Of(ExprValue.FromBool(true));
            case JsonValueKind.False:
                return BindingValue.Of(ExprValue.FromBool(false));
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return BindingValue.Failed(ReasonCodes.MissingValue);
            default:
                return BindingValue.Failed(ReasonCodes.TypeMismatch);
        }
    }
}
