// File: QueueFieldRules.cs
// The pure rules of a work queue item's REPORTING FIELDS (build-queue-dispatch, owner decision of 2026-11-28, item 5): a short, typed, flat list of named values an author chooses to
// show and export next to an item (invoice number, amount, due date, "was paid"). The same rules apply to the input fields written to InputMetadata when an item is added and to the
// output fields written to OutputData when its run ends. No I/O, no clock.
//   Count   at most 30 per item.
//   Name    ^[A-Za-z0-9_]{1,64}$ and unique within the item (the CSV export turns each name into a column).
//   Types   text (a JSON string, at most 400 characters), number (a finite JSON number, or text that reads as one), date (a JSON string, yyyy-MM-dd or a UTC ISO date-time ending in Z), boolean (true or false, or text that reads as one).
//           Typed fields accept text that reads as the declared type (owner fix 2, 2026-11-29), so a CSV text column flows through: number from text parsed with the invariant culture ("12.5", "-3", "1e3"; NaN, Infinity and empty are refused),
//           boolean from "true"/"false"/"yes"/"no" in any case. The stored value is the normalised typed JSON value, never the text.
// A wrong type is a refusal that names the FIELD (its name is safe text by the name rule) and never the value.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentPlatform.QueuesService.Domain.Dispatch;

/// <summary>The four reporting field types.</summary>
public enum QueueFieldType
{
    /// <summary>Text of at most 400 characters.</summary>
    Text,

    /// <summary>A finite number.</summary>
    Number,

    /// <summary>A date (yyyy-MM-dd) or a UTC date-time (ISO 8601 ending in Z).</summary>
    Date,

    /// <summary>Yes or no.</summary>
    Boolean,
}

/// <summary>One reporting field as it arrives: a name, the type the author declared and the evaluated value.</summary>
/// <param name="Name">The field name.</param>
/// <param name="Type">The declared type name (text, number, date, boolean; case-insensitive).</param>
/// <param name="Value">The evaluated value as JSON.</param>
public sealed record QueueReportingField(string Name, string Type, JsonElement Value);

/// <summary>The outcome of validating a list of fields.</summary>
/// <param name="FieldName">Null when the list is valid; else the offending field's name (safe text) or null with <see cref="Invalid"/> true when the name itself is unsafe.</param>
/// <param name="Invalid">True when the list is not valid.</param>
/// <param name="Fields">The valid fields as a name-to-value map, in the order given (values already normalised and cleaned); empty when invalid.</param>
public sealed record QueueFieldCheck(string? FieldName, bool Invalid, IReadOnlyList<KeyValuePair<string, JsonElement>> Fields)
{
    /// <summary>Gets a successful, empty check.</summary>
    public static QueueFieldCheck Ok(IReadOnlyList<KeyValuePair<string, JsonElement>> fields) => new(null, false, fields);

    /// <summary>Builds a refusal that names one field (or none, when the name is not safe to show).</summary>
    public static QueueFieldCheck Refuse(string? fieldName) => new(fieldName, true, Array.Empty<KeyValuePair<string, JsonElement>>());
}

/// <summary>Pure validation of reporting fields.</summary>
public static class QueueFieldRules
{
    /// <summary>The most fields one item may carry.</summary>
    public const int MaxFields = 30;

    /// <summary>Longest field name.</summary>
    public const int MaxNameLength = 64;

    /// <summary>Longest text value.</summary>
    public const int MaxTextLength = 400;

    private static readonly Regex NamePattern = new("^[A-Za-z0-9_]{1,64}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly string[] DateFormats = { "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'" };

    /// <summary>Checks that a name is acceptable.</summary>
    /// <param name="name">The name.</param>
    /// <returns>True for 1 to 64 letters, digits and underscores.</returns>
    public static bool IsValidName(string? name) => name is not null && NamePattern.IsMatch(name);

    /// <summary>Parses a declared type name.</summary>
    /// <param name="type">text, number, date or boolean (case-insensitive).</param>
    /// <param name="parsed">The type.</param>
    /// <returns>True when known.</returns>
    public static bool TryParseType(string? type, out QueueFieldType parsed)
    {
        parsed = QueueFieldType.Text;
        if (type is null)
        {
            return false;
        }

        switch (type.ToLowerInvariant())
        {
            case "text":
                parsed = QueueFieldType.Text;
                return true;
            case "number":
                parsed = QueueFieldType.Number;
                return true;
            case "date":
                parsed = QueueFieldType.Date;
                return true;
            case "boolean":
                parsed = QueueFieldType.Boolean;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Validates a list of fields and returns the cleaned name-to-value pairs.</summary>
    /// <param name="fields">The fields (null or empty is valid and yields none).</param>
    /// <param name="redact">The shared run-text redaction filter applied to every text value, or null.</param>
    /// <returns>The check.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse more than 30 fields (no field named).
    /// 2. For each field: refuse an unsafe name (no name shown) or a repeated name.
    /// 3. Refuse an unknown type, then a value whose JSON kind or format does not fit the type (the field is named).
    /// 4. Clean text values (redact, remove control and bidi characters) and cut them at 400 characters; numbers and booleans pass as JSON values, or are read from text (invariant culture; yes/no) and stored as the typed JSON value; dates must parse as yyyy-MM-dd or a UTC ISO date-time and are kept as written.
    /// </remarks>
    public static QueueFieldCheck Validate(IReadOnlyList<QueueReportingField>? fields, Func<string, string>? redact)
    {
        if (fields is null || fields.Count == 0)
        {
            return QueueFieldCheck.Ok(Array.Empty<KeyValuePair<string, JsonElement>>());
        }

        if (fields.Count > MaxFields)
        {
            return QueueFieldCheck.Refuse(null);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<KeyValuePair<string, JsonElement>>(fields.Count);
        foreach (var field in fields)
        {
            if (!IsValidName(field.Name))
            {
                return QueueFieldCheck.Refuse(null);
            }

            if (!seen.Add(field.Name) || !TryParseType(field.Type, out var type))
            {
                return QueueFieldCheck.Refuse(field.Name);
            }

            if (!TryNormalise(type, field.Value, redact, out var normalised))
            {
                return QueueFieldCheck.Refuse(field.Name);
            }

            result.Add(new KeyValuePair<string, JsonElement>(field.Name, normalised));
        }

        return QueueFieldCheck.Ok(result);
    }

    /// <summary>Checks one value against its type and returns the cleaned value.</summary>
    private static bool TryNormalise(QueueFieldType type, JsonElement value, Func<string, string>? redact, out JsonElement normalised)
    {
        normalised = default;
        switch (type)
        {
            case QueueFieldType.Text when value.ValueKind == JsonValueKind.String:
            {
                var raw = value.GetString() ?? string.Empty;
                if (raw.Length > MaxTextLength)
                {
                    return false;
                }

                var cleaned = QueueTextSanitizer.Clean(raw, redact);
                if (cleaned.Length > MaxTextLength)
                {
                    cleaned = cleaned[..MaxTextLength];
                }

                normalised = ToElement(cleaned);
                return true;
            }

            case QueueFieldType.Number when value.ValueKind == JsonValueKind.Number:
                if (!value.TryGetDouble(out var number) || double.IsNaN(number) || double.IsInfinity(number))
                {
                    return false;
                }

                normalised = value.Clone();
                return true;

            case QueueFieldType.Boolean when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                normalised = value.Clone();
                return true;

            case QueueFieldType.Date when value.ValueKind == JsonValueKind.String:
            {
                var text = value.GetString() ?? string.Empty;
                if (!DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date))
                {
                    return false;
                }

                _ = date;
                normalised = ToElement(text);
                return true;
            }

            case QueueFieldType.Number when value.ValueKind == JsonValueKind.String:
                if (!TryReadNumberText(value.GetString(), out var parsed))
                {
                    return false;
                }

                using (var numberDocument = JsonDocument.Parse(JsonSerializer.Serialize(parsed)))
                {
                    normalised = numberDocument.RootElement.Clone();
                }

                return true;

            case QueueFieldType.Boolean when value.ValueKind == JsonValueKind.String:
                if (!TryReadBooleanText(value.GetString(), out var flag))
                {
                    return false;
                }

                using (var flagDocument = JsonDocument.Parse(flag ? "true" : "false"))
                {
                    normalised = flagDocument.RootElement.Clone();
                }

                return true;

            default:
                return false;
        }
    }

    /// <summary>Reads text as a finite number with the invariant culture.</summary>
    /// <param name="text">The text (surrounding white space is ignored).</param>
    /// <param name="number">The number.</param>
    /// <returns>True for a finite number such as 12.5, -3 or 1e3; false for empty text, NaN, Infinity or anything else.</returns>
    /// <remarks>Steps: trim; refuse empty; parse with NumberStyles.Float (no thousands separators) and the invariant culture; refuse NaN and infinities (including overflow).</remarks>
    private static bool TryReadNumberText(string? text, out double number)
    {
        number = 0;
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && !double.IsNaN(number) && !double.IsInfinity(number);
    }

    /// <summary>Reads text as a boolean.</summary>
    /// <param name="text">The text (surrounding white space is ignored).</param>
    /// <param name="value">The boolean.</param>
    /// <returns>True for true/false/yes/no in any case; false for anything else.</returns>
    /// <remarks>Steps: trim and lower-case with the invariant culture; map true and yes to true, false and no to false; refuse the rest.</remarks>
    private static bool TryReadBooleanText(string? text, out bool value)
    {
        value = false;
        switch (text?.Trim().ToLowerInvariant())
        {
            case "true":
            case "yes":
                value = true;
                return true;
            case "false":
            case "no":
                return true;
            default:
                return false;
        }
    }

    /// <summary>Wraps a string as a JSON element.</summary>
    private static JsonElement ToElement(string text)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(text));
        return document.RootElement.Clone();
    }

    /// <summary>Serialises name-to-value pairs as a compact JSON object (names in the order given).</summary>
    /// <param name="fields">The valid fields.</param>
    /// <returns>The JSON text of the object.</returns>
    public static string ToJsonObject(IReadOnlyList<KeyValuePair<string, JsonElement>> fields)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var pair in fields)
            {
                writer.WritePropertyName(pair.Key);
                pair.Value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}

/// <summary>Removes what hides or reorders text in a stored string.</summary>
public static class QueueTextSanitizer
{
    /// <summary>Applies the shared filter, then removes control characters (except a line feed), bidi controls and zero-width characters.</summary>
    /// <param name="text">The text.</param>
    /// <param name="filter">The shared redaction filter, or null.</param>
    /// <returns>The cleaned text.</returns>
    public static string Clean(string text, Func<string, string>? filter)
    {
        var filtered = filter is null ? text : filter(text);
        var builder = new StringBuilder(filtered.Length);
        foreach (var c in filtered)
        {
            if ((char.IsControl(c) && c != '\n') || QueueDispatchRules.IsBidiOrInvisible(c))
            {
                continue;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }
}
