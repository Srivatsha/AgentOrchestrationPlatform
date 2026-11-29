// File: QueueFieldsPayload.cs
// Turns the REPORTING FIELDS of a work queue step (the Add to work queue step and the End step) into the typed, cleaned form the queue service stores, on the Runner side (build-queue-dispatch,
// owner decisions of 2026-11-28, item 5). The authored property is a JSON list of { name, type, value }; the orchestrator adds "ReportingFieldsResolved" (the same list with every value
// resolved) when the list held bindings, and without bindings the executor resolves the literal list itself with an empty scope (QueueBulkBinding.TryResolveFields).
// The type and size rules are the queue service's own (QueueFieldRules, shared Domain code): at most 30 fields, safe unique names, text up to 400 characters, a finite number, a date
// (yyyy-MM-dd or a UTC date-time) or a boolean. Text values pass the shared run-text redaction and have control, bidi and zero-width characters removed. A wrong type names the FIELD, never
// the value. Pure apart from the redaction delegate: no I/O, no clock.

using System.Text;
using System.Text.Json;

using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.QueuesService.Domain.Dispatch;

namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>Reads, type-checks and cleans a step's reporting fields.</summary>
public static class QueueFieldsPayload
{
    /// <summary>The scope used when a literal list needs no data.</summary>
    private static readonly BindingScope EmptyScope = new(null, new Dictionary<string, RetainedOutput>(), new Dictionary<string, AssetBindingValue>(), null);

    /// <summary>Gets a step's reporting field list with every value resolved.</summary>
    /// <param name="properties">The node properties.</param>
    /// <param name="resolvedListJson">The resolved list text (<c>[]</c> when none).</param>
    /// <param name="failedField">The field named by a problem, or null.</param>
    /// <returns>True when a list (possibly empty) is available.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Prefer the resolved copy the orchestrator stored beside the authored list.
    /// 2. Otherwise a blank list is empty, a list that still holds bindings was not resolved (refused), and a literal list is resolved with an empty scope.
    /// </remarks>
    public static bool TryGetResolved(IReadOnlyDictionary<string, string> properties, out string resolvedListJson, out string? failedField)
    {
        resolvedListJson = "[]";
        failedField = null;
        if (properties.TryGetValue(QueueBulkBinding.ReportingFieldsKey + NodeBindings.ResolvedSuffix, out var resolved) && !string.IsNullOrWhiteSpace(resolved))
        {
            resolvedListJson = resolved;
            return true;
        }

        if (!properties.TryGetValue(QueueBulkBinding.ReportingFieldsKey, out var authored) || string.IsNullOrWhiteSpace(authored))
        {
            return true;
        }

        if (BindingTemplate.ContainsBinding(authored))
        {
            return false;
        }

        return QueueBulkBinding.TryResolveFields(authored, EmptyScope, out resolvedListJson, out failedField);
    }

    /// <summary>Type-checks a resolved list and builds the typed array the queue service takes, plus the name-to-value object.</summary>
    /// <param name="resolvedListJson">The resolved list (<c>[ { name, type, value } ]</c>).</param>
    /// <param name="redact">The shared run-text redaction delegate, or null.</param>
    /// <param name="fieldsJson">The cleaned <c>[ { name, type, value } ]</c> array (type in lower case), or null when the list is empty.</param>
    /// <param name="valuesJson">The cleaned flat object <c>{ name: value }</c>, or null when the list is empty.</param>
    /// <param name="badField">The field a type problem names (safe text), or null.</param>
    /// <returns>True when the list is valid (an empty list is valid).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the list into QueueReportingField entries (an unparsable list is invalid with no field named).
    /// 2. Validate with the queue service's own rules and the redaction delegate; a refusal names the field only.
    /// 3. Write the cleaned values twice: as the typed array (types as declared, lower case) and as the flat object.
    /// </remarks>
    public static bool TryBuild(string resolvedListJson, Func<string, string>? redact, out string? fieldsJson, out string? valuesJson, out string? badField)
    {
        fieldsJson = null;
        valuesJson = null;
        badField = null;
        var entries = new List<QueueReportingField>();
        try
        {
            using var document = JsonDocument.Parse(resolvedListJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object
                    || !entry.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String
                    || !entry.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String
                    || !entry.TryGetProperty("value", out var value))
                {
                    return false;
                }

                entries.Add(new QueueReportingField(name.GetString()!, type.GetString()!, value.Clone()));
            }
        }
        catch (JsonException)
        {
            return false;
        }

        if (entries.Count == 0)
        {
            return true;
        }

        var check = QueueFieldRules.Validate(entries, redact);
        if (check.Invalid)
        {
            badField = check.FieldName;
            return false;
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            for (var i = 0; i < check.Fields.Count; i++)
            {
                writer.WriteStartObject();
                writer.WriteString("name", check.Fields[i].Key);
                writer.WriteString("type", entries[i].Type.ToLowerInvariant());
                writer.WritePropertyName("value");
                check.Fields[i].Value.WriteTo(writer);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        fieldsJson = Encoding.UTF8.GetString(stream.ToArray());
        valuesJson = QueueFieldRules.ToJsonObject(check.Fields);
        return true;
    }
}
