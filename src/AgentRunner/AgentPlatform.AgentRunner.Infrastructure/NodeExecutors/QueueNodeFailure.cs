// File: QueueNodeFailure.cs
// Builds the failure result of the work queue steps (build-queue-dispatch): a stable code, a fixed plain text that says "work queue", and the code (plus a row number and a field NAME when the
// refusal concerns one) in the output as { errorCode, row?, field? }. Never a value, a reference, a batch id or a response body. Only QUEUE_UNAVAILABLE is Transient.
// The Runner-only bulk codes (QUEUE_BULK_ROWS_MISSING, QUEUE_BULK_TOO_MANY_ROWS, QUEUE_BULK_TOO_LARGE) have their texts here; every other code uses QueueDispatchCodes.FixedText.

namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Globalization;
using System.Text.Json;

using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.QueuesService.Domain.Dispatch;

/// <summary>Failure results of the queue steps.</summary>
internal static class QueueNodeFailure
{
    /// <summary>Builds a failure whose text is the code's fixed text.</summary>
    /// <param name="nodeId">The node.</param>
    /// <param name="code">The stable code.</param>
    /// <param name="transient">True only for QUEUE_UNAVAILABLE.</param>
    /// <returns>The failed result.</returns>
    public static NodeResult Of(string nodeId, string code, bool transient) => Of(nodeId, code, transient, null, null, null, null);

    /// <summary>Builds a failure that may name a row position, a field name, a rule and counts.</summary>
    /// <param name="nodeId">The node.</param>
    /// <param name="code">The stable code.</param>
    /// <param name="transient">True only for QUEUE_UNAVAILABLE.</param>
    /// <param name="row">The 1-based row position, or null.</param>
    /// <param name="field">A safe field name, or null.</param>
    /// <param name="rule">The row rule, or null.</param>
    /// <param name="counts">Row count and max for the too-many-rows text, or null.</param>
    /// <returns>The failed result.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Pick the text: a row or field refusal gets its sentence with the row number and field name (both safe, never a value); the Runner-only codes their own; every other code its fixed text.
    /// 2. Write the code, and the row and field when given, into the output so a later step or a person can see exactly which one.
    /// </remarks>
    public static NodeResult Of(string nodeId, string code, bool transient, int? row, string? field, string? rule, (int Rows, int Max)? counts)
    {
        var safeField = field is not null && QueueFieldRules.IsValidName(field) ? field : null;
        if (field is not null && safeField is null && code == QueueBulkBinding.RowInvalid)
        {
            // A mapping member path (it may hold dots or brackets) is the author's own text, never a value; allow it when it is short and printable.
            safeField = field.Length <= 64 && field.All(c => !char.IsControl(c) && c != '"') ? field : null;
        }

        var text = TextFor(code, row, safeField, rule, counts);
        var output = new Dictionary<string, object?> { ["errorCode"] = code };
        if (row is not null)
        {
            output["row"] = row;
        }

        if (safeField is not null)
        {
            output["field"] = safeField;
        }

        return NodeResult.Failed(
            nodeId,
            transient ? NodeErrorCategory.Transient : NodeErrorCategory.Validation,
            $"{code}: {text}",
            JsonSerializer.Serialize(output));
    }

    /// <summary>Gets the plain text of a failure.</summary>
    /// <param name="code">The stable code.</param>
    /// <param name="row">The row position, or null.</param>
    /// <param name="field">A safe field name, or null.</param>
    /// <param name="rule">The row rule, or null.</param>
    /// <param name="counts">Row count and max, or null.</param>
    /// <returns>The text; never a value.</returns>
    public static string TextFor(string code, int? row, string? field, string? rule, (int Rows, int Max)? counts)
    {
        var r = row?.ToString(CultureInfo.InvariantCulture);
        switch (code)
        {
            case QueueBulkBinding.RowsMissing:
                return "Bulk: Rows must be a list with at least one row. Nothing was added.";
            case QueueBulkBinding.TooManyRows:
                return counts is { } c
                    ? $"Bulk: the list has {c.Rows.ToString(CultureInfo.InvariantCulture)} rows, more than Max rows ({c.Max.ToString(CultureInfo.InvariantCulture)}). Nothing was added."
                    : "Bulk: the list has more rows than Max rows. Nothing was added.";
            case QueueBulkBinding.TooLarge:
                return "Bulk: the rows are too large to add in one step. Nothing was added.";
            case QueueBulkBinding.RowInvalid when r is not null:
                return rule switch
                {
                    "no_value" when field is not null => $"Bulk: row {r} has no value for \"{field}\". Nothing was added.",
                    "not_object" => $"Bulk: row {r} is not an object. Nothing was added.",
                    "reference" => $"Bulk: row {r} has a reference that is not valid. Nothing was added.",
                    "content" => $"Bulk: row {r} has content that is not a valid JSON object. Nothing was added.",
                    "content_too_large" => $"Bulk: row {r} is larger than one work queue item may be. Nothing was added.",
                    _ => $"Bulk: row {r} is not valid. Nothing was added.",
                };
            case QueueBulkBinding.FieldInvalid:
                return (r, field) switch
                {
                    (not null, not null) => $"Bulk: row {r}: the reporting field \"{field}\" has the wrong type or is too long. Nothing was added.",
                    (not null, null) => $"Bulk: row {r}: the reporting fields are not valid. Nothing was added.",
                    (null, not null) => $"The reporting field \"{field}\" has the wrong type or is too long.",
                    _ => QueueDispatchCodes.FixedText(code),
                };
            case QueueDispatchCodes.ReferenceExists when r is null && rule == "bulk":
                return "Bulk: a reference is already used by another item of this work queue. Set On duplicate to Skip to skip such rows. Nothing was added.";
            default:
                return QueueDispatchCodes.FixedText(code);
        }
    }
}
