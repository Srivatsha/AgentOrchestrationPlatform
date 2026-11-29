// File: QueueTerminalReader.cs
// Reads what a performer run's last node (its End step) handed to the queue consumer, and builds the item's OutputData (build-queue-dispatch, owner decisions of 2026-11-28, items 4 to 6).
// Pure: no I/O. The terminal node's output is one JSON object with up to three members, and the consumer reads ONLY these:
//   "queueItemResult"  an object, the declared result (depth, size and redaction rules of QueueResultReader, which still does that part)
//   "queueItemFields"  a FLAT object of typed values the End step's "Reporting fields" produced: at most 30 members, names ^[A-Za-z0-9_]{1,64}$, each value a string (at most 400
//                      characters), a number or a boolean. Re-validated here and redacted again (shared filter, control and bidi characters removed), whatever the Runner already did.
//   "queueFailure"     { "reasonCode": "^[A-Z0-9_]{1,50}$", "errorMessage": "<=500 characters" } the Business failure the End step declared
// Everything else in the output, and everything outside these three members, never reaches the item: a workflow sets only fields, result and its Business reason; the outcome, the
// category and the attempts come from the platform.
// OutputData = { "v":1, "outcome":"Successful|Failed|Cancelled", "result"?:{..}, "resultError"?:"RESULT_..", "fields"?:{..}, "fieldsError"?:"FIELDS_.." }, at most 16384 characters (the column's
// CHECK). When the assembled text is longer the item is never failed for it: fields are dropped first (fieldsError FIELDS_TOO_LARGE), then the result (resultError RESULT_TOO_LARGE).

using System.Text;
using System.Text.Json;

using AgentPlatform.QueuesService.Domain.Dispatch;

namespace AgentPlatform.QueueConsumer.Application;

/// <summary>What the terminal node's output declared.</summary>
/// <param name="Result">The declared result reading (QueueResultReader).</param>
/// <param name="FieldsJson">The cleaned fields object as compact JSON, or null.</param>
/// <param name="FieldsError">FIELDS_INVALID when the declared fields were refused, else null.</param>
/// <param name="FailureReasonCode">The declared Business reason code when valid, else null.</param>
/// <param name="FailureMessage">The declared Business error message (redacted, cleaned, at most 500 characters) when valid, else null.</param>
/// <param name="FailureDeclared">True only when the End step wrote the queueDeclared sentinel AND a queueFailure object: the workflow deliberately ended Failed. The only signal of a Business failure.</param>
public sealed record QueueTerminalReading(QueueItemResultReading Result, string? FieldsJson, string? FieldsError, string? FailureReasonCode, string? FailureMessage, bool FailureDeclared = false);

/// <summary>Reads the terminal output and builds OutputData.</summary>
public static class QueueTerminalReader
{
    /// <summary>The member holding the typed reporting fields.</summary>
    public const string FieldsMember = "queueItemFields";

    /// <summary>The sentinel member the End step writes when it declares any of the three members; without it nothing is read (a carried-forward output cannot forge them).</summary>
    public const string DeclaredMember = "queueDeclared";

    /// <summary>The member holding the declared Business failure.</summary>
    public const string FailureMember = "queueFailure";

    /// <summary>Longest stored OutputData, in characters (the column's CHECK).</summary>
    public const int MaxOutputLength = 16384;

    /// <summary>Longest Business error message.</summary>
    public const int MaxFailureMessageLength = 500;

    /// <summary>Error code stored when the fields were refused.</summary>
    public const string FieldsInvalid = "FIELDS_INVALID";

    /// <summary>Error code stored when the fields did not fit with the rest of OutputData.</summary>
    public const string FieldsTooLarge = "FIELDS_TOO_LARGE";

    /// <summary>The reason code of a Business failure the End step did not name.</summary>
    public const string DefaultBusinessReason = "BUSINESS_FAILED";

    /// <summary>The plain message of a Business failure the End step did not describe.</summary>
    public const string DefaultBusinessMessage = "The workflow stopped this item on purpose.";

    /// <summary>Reads the declared result, fields and Business failure out of a finished run's recorded output.</summary>
    /// <param name="runOutputJson">The run's recorded output (the Runner's WorkflowRunOutput JSON).</param>
    /// <param name="filter">The shared run-text redaction filter (applied to the failure message), or null.</param>
    /// <param name="dataFilter">The secrets-only filter for the item data (declared result and reporting fields; emails kept), or null to use <paramref name="filter"/> for them too.</param>
    /// <returns>The reading; every member empty when nothing was declared.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Find the last node's output object (the run output's outputPayloadJson, a string holding JSON or an object); nothing readable means nothing declared.
    /// 2. Require the sentinel "queueDeclared": true that only the End step writes. Without it (a carried-forward output of an earlier node, or the shape of a run started before the sentinel existed)
    ///    nothing is read: no result, no fields, no failure (a Failed run then gets the default Business code BUSINESS_FAILED). Then take the declared result from QueueResultReader (unchanged rules).
    /// 3. Fields: a flat object of at most 30 members with safe names and string (400), number or boolean values; anything else refuses ALL fields (FIELDS_INVALID). Strings are redacted again
    ///    and cleaned; names are kept as they are (they are safe by the name rule).
    /// 4. Failure: reasonCode must match ^[A-Z0-9_]{1,50}$ and errorMessage must be a string; a bad code falls back to BUSINESS_FAILED and a bad or missing message to a plain default; the
    ///    message is redacted, cleaned and cut at 500 characters.
    /// </remarks>
    public static QueueTerminalReading Read(string? runOutputJson, Func<string, string>? filter, Func<string, string>? dataFilter = null)
    {
        var itemDataFilter = dataFilter ?? filter;
        var none = new QueueTerminalReading(new QueueItemResultReading(null, null), null, null, null, null);
        if (!TryGetTerminalObject(runOutputJson, out var terminal))
        {
            return none;
        }

        using (terminal)
        {
            var root = terminal!.RootElement;
            if (!TryGet(root, DeclaredMember, out var sentinel) || sentinel.ValueKind != JsonValueKind.True)
            {
                return none;
            }

            var result = QueueResultReader.Read(runOutputJson, itemDataFilter);
            string? fieldsJson = null;
            string? fieldsError = null;
            if (TryGet(root, FieldsMember, out var fields))
            {
                fieldsJson = CleanFields(fields, itemDataFilter);
                if (fieldsJson is null)
                {
                    fieldsError = FieldsInvalid;
                }
            }

            string? reason = null;
            string? message = null;
            var failureDeclared = false;
            if (TryGet(root, FailureMember, out var failure) && failure.ValueKind == JsonValueKind.Object)
            {
                failureDeclared = true;
                if (TryGet(failure, "reasonCode", out var code) && code.ValueKind == JsonValueKind.String && IsValidReasonCode(code.GetString()))
                {
                    reason = code.GetString();
                }

                if (TryGet(failure, "errorMessage", out var text) && text.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(text.GetString()))
                {
                    message = CleanMessage(text.GetString()!, filter);
                }
            }

            return new QueueTerminalReading(result, fieldsJson, fieldsError, reason, message, failureDeclared);
        }
    }

    /// <summary>Reports whether a reason code is 1 to 50 capital letters, digits and underscores.</summary>
    /// <param name="code">The code.</param>
    /// <returns>True when valid.</returns>
    public static bool IsValidReasonCode(string? code)
    {
        if (string.IsNullOrEmpty(code) || code.Length > 50)
        {
            return false;
        }

        foreach (var c in code)
        {
            if (!((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Redacts, cleans and cuts a message to 500 characters.</summary>
    /// <param name="text">The raw message.</param>
    /// <param name="filter">The shared filter, or null.</param>
    /// <returns>The safe message.</returns>
    public static string CleanMessage(string text, Func<string, string>? filter)
    {
        var cleaned = QueueTextSanitizer.Clean(text, filter).Trim();
        return cleaned.Length > MaxFailureMessageLength ? cleaned[..MaxFailureMessageLength] : cleaned;
    }

    /// <summary>Builds the item's OutputData.</summary>
    /// <param name="outcome">Successful, Failed or Cancelled.</param>
    /// <param name="result">The declared result reading (a failed item may still carry one).</param>
    /// <param name="fieldsJson">The cleaned fields object, or null.</param>
    /// <param name="fieldsError">The fields error code, or null.</param>
    /// <returns>The compact JSON, at most <see cref="MaxOutputLength"/> characters.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Write v, outcome, then result (or resultError), then fields (or fieldsError).
    /// 2. When longer than the cap, rebuild without the fields (fieldsError FIELDS_TOO_LARGE); when still longer, without the result (resultError RESULT_TOO_LARGE).
    /// </remarks>
    public static string BuildOutputData(string outcome, QueueItemResultReading result, string? fieldsJson, string? fieldsError)
    {
        var text = Compose(outcome, result.ResultJson, result.ResultError, fieldsJson, fieldsError);
        if (text.Length <= MaxOutputLength)
        {
            return text;
        }

        text = Compose(outcome, result.ResultJson, result.ResultError, null, FieldsTooLarge);
        if (text.Length <= MaxOutputLength)
        {
            return text;
        }

        return Compose(outcome, null, QueueResultReader.TooLarge, null, FieldsTooLarge);
    }

    /// <summary>Writes the OutputData text from its parts.</summary>
    private static string Compose(string outcome, string? resultJson, string? resultError, string? fieldsJson, string? fieldsError)
    {
        var builder = new StringBuilder("{\"v\":1,\"outcome\":");
        builder.Append(JsonSerializer.Serialize(outcome));
        if (resultJson is not null)
        {
            builder.Append(",\"result\":").Append(resultJson);
        }
        else if (resultError is not null)
        {
            builder.Append(",\"resultError\":").Append(JsonSerializer.Serialize(resultError));
        }

        if (fieldsJson is not null)
        {
            builder.Append(",\"fields\":").Append(fieldsJson);
        }
        else if (fieldsError is not null)
        {
            builder.Append(",\"fieldsError\":").Append(JsonSerializer.Serialize(fieldsError));
        }

        return builder.Append('}').ToString();
    }

    /// <summary>Validates and rewrites the declared fields object; null when it is not acceptable.</summary>
    private static string? CleanFields(JsonElement fields, Func<string, string>? filter)
    {
        if (fields.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var pairs = new List<KeyValuePair<string, JsonElement>>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in fields.EnumerateObject())
        {
            if (pairs.Count >= QueueFieldRules.MaxFields || !QueueFieldRules.IsValidName(property.Name) || !seen.Add(property.Name))
            {
                return null;
            }

            JsonElement value;
            switch (property.Value.ValueKind)
            {
                case JsonValueKind.String:
                {
                    var raw = property.Value.GetString() ?? string.Empty;
                    if (raw.Length > QueueFieldRules.MaxTextLength)
                    {
                        return null;
                    }

                    var cleaned = QueueTextSanitizer.Clean(raw, filter);
                    if (cleaned.Length > QueueFieldRules.MaxTextLength)
                    {
                        cleaned = cleaned[..QueueFieldRules.MaxTextLength];
                    }

                    using var document = JsonDocument.Parse(JsonSerializer.Serialize(cleaned));
                    value = document.RootElement.Clone();
                    break;
                }

                case JsonValueKind.Number when property.Value.TryGetDouble(out var number) && !double.IsNaN(number) && !double.IsInfinity(number):
                case JsonValueKind.True:
                case JsonValueKind.False:
                    value = property.Value.Clone();
                    break;
                default:
                    return null;
            }

            pairs.Add(new KeyValuePair<string, JsonElement>(property.Name, value));
        }

        return pairs.Count == 0 ? null : QueueFieldRules.ToJsonObject(pairs);
    }

    /// <summary>Finds the last node's output object inside the run's recorded output.</summary>
    private static bool TryGetTerminalObject(string? runOutputJson, out JsonDocument? terminal)
    {
        terminal = null;
        if (string.IsNullOrWhiteSpace(runOutputJson))
        {
            return false;
        }

        try
        {
            using var outer = JsonDocument.Parse(runOutputJson);
            if (!TryGet(outer.RootElement, "outputPayloadJson", out var payload))
            {
                return false;
            }

            JsonDocument inner;
            if (payload.ValueKind == JsonValueKind.String)
            {
                if (string.IsNullOrWhiteSpace(payload.GetString()))
                {
                    return false;
                }

                inner = JsonDocument.Parse(payload.GetString()!);
            }
            else if (payload.ValueKind == JsonValueKind.Object)
            {
                inner = JsonDocument.Parse(payload.GetRawText());
            }
            else
            {
                return false;
            }

            if (inner.RootElement.ValueKind != JsonValueKind.Object)
            {
                inner.Dispose();
                return false;
            }

            terminal = inner;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Case-insensitive property lookup (the Runner and the Gateway differ in naming policy).</summary>
    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }
}
