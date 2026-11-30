// File: QueueBulkBinding.cs
// Pure binding helpers of the work queue steps (build-queue-dispatch, owner decisions of 2026-11-28): the "Reporting fields" list shared by the Add to work queue step and the End step,
// and the BULK evaluation of the Add to work queue step (one item per row of a list). Application layer: it references no other component, so it knows nothing of the queue service's
// own rules; the executors (Infrastructure) type-check, redact and size-check what comes out of here before anything is sent.
//
// REPORTING FIELDS property: a JSON array of { "name", "type": text|number|date|boolean, "value" } (at most 30). Only "value" is bindable: a string that is exactly one binding keeps its JSON type,
// any other string is text with bindings interpolated, a number/boolean/null is a literal. The resolved list is stored beside the authored text under "ReportingFieldsResolved" (NodeBindings.ResolvedSuffix).
//
// BULK evaluation (Mode = bulk): Rows is a binding to a list (for example {{nodes.read_attachment.output.rows}}). Every row is bound as {{item.X}} through the SAME LoopFrame mechanism a For Each uses
// (LoopFrame(itemJson, index, count)), and {{item._row}} is the row's own "_row" when it has one (a table read adds it) else its 1-based position. Content (a JSON mapping), Reference and the reporting
// fields are evaluated once per row. The answer is ONE JSON text stored under "BulkItemsResolved":
//   success  { "items": [ { "row": 1, "content": {..}, "reference": "x"|null, "fields": [ { "name", "type", "value" } ] } ] }
//   refusal  { "error": { "code", "row"?, "field"?, "rule"?, "rows"?, "max"? } }      (a stable code, a row POSITION and a field NAME only, never a value)
// "row" is the 1-based position in the list: it is also what the server keys idempotency on. A refusal here is data, not an exception, so the step fails with a stable code and plain text.
// Deterministic: no clock, no randomness, no I/O, so the orchestrator may call it inside RunTask and replay it.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentPlatform.AgentRunner.Application.Bindings;

/// <summary>Reporting field and bulk row evaluation for the work queue steps.</summary>
public static class QueueBulkBinding
{
    /// <summary>The property holding the reporting fields list (both the Add to work queue step and the End step).</summary>
    public const string ReportingFieldsKey = "ReportingFields";

    /// <summary>The property holding the list of rows (bulk mode only).</summary>
    public const string RowsKey = "Rows";

    /// <summary>The property holding the mode: single (default) or bulk.</summary>
    public const string ModeKey = "Mode";

    /// <summary>The property the resolver adds with the evaluated rows (or the refusal).</summary>
    public const string BulkResolvedKey = "BulkItemsResolved";

    /// <summary>The most reporting fields one item may carry.</summary>
    public const int MaxFields = 30;

    /// <summary>The most rows one bulk step may add (also the per-run cap).</summary>
    public const int MaxRowsCeiling = 500;

    /// <summary>The largest evaluated bulk text, in UTF-8 bytes (bounds the activity input; the server's body limit is 8 MiB).</summary>
    public const int MaxResolvedBytes = 2 * 1024 * 1024;

    /// <summary>Refusal code: Rows is missing, not a list, or empty.</summary>
    public const string RowsMissing = "QUEUE_BULK_ROWS_MISSING";

    /// <summary>Refusal code: the list has more rows than MaxRows.</summary>
    public const string TooManyRows = "QUEUE_BULK_TOO_MANY_ROWS";

    /// <summary>Refusal code: the evaluated rows are larger than one step may send.</summary>
    public const string TooLarge = "QUEUE_BULK_TOO_LARGE";

    /// <summary>Refusal code of a row problem (shared with the queue service's own code).</summary>
    public const string RowInvalid = "QUEUE_ROW_INVALID";

    /// <summary>Refusal code of a reporting field problem (shared with the queue service's own code).</summary>
    public const string FieldInvalid = "QUEUE_FIELD_INVALID";

    /// <summary>Refusal code of a content problem (shared with the queue service's own code).</summary>
    public const string ContentInvalid = "QUEUE_CONTENT_INVALID";

    /// <summary>True when the node's Mode is bulk.</summary>
    /// <param name="properties">The node properties.</param>
    public static bool IsBulk(IReadOnlyDictionary<string, string> properties) =>
        properties.TryGetValue(ModeKey, out var mode) && string.Equals(mode?.Trim(), "bulk", StringComparison.OrdinalIgnoreCase);

    /// <summary>Every binding reference in the "value" members of a reporting fields list (empty when it does not parse), so the orchestrator retains the outputs they read.</summary>
    /// <param name="listJson">The authored list text.</param>
    public static IReadOnlyList<BindingReference> FindFieldReferences(string? listJson)
    {
        var found = new List<BindingReference>();
        if (string.IsNullOrWhiteSpace(listJson))
        {
            return found;
        }

        try
        {
            using var document = JsonDocument.Parse(listJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return found;
            }

            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String)
                {
                    found.AddRange(BindingResolver.FindReferences(value.GetString()));
                }
            }
        }
        catch (JsonException)
        {
            // Not a list: the executor refuses it with a stable code.
        }

        return found;
    }

    /// <summary>Evaluates a reporting fields list against a scope into <c>[ { name, type, value } ]</c>.</summary>
    /// <param name="listJson">The authored list (blank means none).</param>
    /// <param name="scope">What bindings may read.</param>
    /// <param name="resolvedJson">The resolved array text on success (<c>[]</c> when none).</param>
    /// <param name="failedField">The field name when one field's value could not be resolved; null when the list itself is malformed (no name is safe to show).</param>
    /// <param name="cache">The parse cache of the enclosing resolution, or null to use one private to this call.</param>
    /// <returns>True when the list is well formed and every value resolved.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Blank is an empty list. Otherwise it must be a JSON array of at most 30 objects with exactly the members name, type and value (name and type are strings).
    /// 2. A string value is resolved as JSON through the binding resolver (a single binding keeps its type); any other JSON value is a literal.
    /// 3. Write the entries in order. Type and size rules are NOT judged here (the executor does, with the queue service's field rules).
    /// </remarks>
    public static bool TryResolveFields(string? listJson, BindingScope scope, out string resolvedJson, out string? failedField, BindingParseCache? cache = null)
    {
        resolvedJson = "[]";
        failedField = null;
        if (string.IsNullOrWhiteSpace(listJson))
        {
            return true;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(listJson);
        }
        catch (JsonException)
        {
            return false;
        }

        using var owned = cache is null ? new BindingParseCache() : null;
        cache ??= owned!;
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() > MaxFields)
            {
                return false;
            }

            var array = new JsonArray();
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    return false;
                }

                string? name = null;
                string? type = null;
                JsonElement value = default;
                var hasValue = false;
                foreach (var member in entry.EnumerateObject())
                {
                    switch (member.Name)
                    {
                        case "name" when member.Value.ValueKind == JsonValueKind.String:
                            name = member.Value.GetString();
                            break;
                        case "type" when member.Value.ValueKind == JsonValueKind.String:
                            type = member.Value.GetString();
                            break;
                        case "value":
                            value = member.Value;
                            hasValue = true;
                            break;
                        default:
                            return false;
                    }
                }

                if (name is null || type is null || !hasValue)
                {
                    return false;
                }

                JsonNode? node;
                if (value.ValueKind == JsonValueKind.String)
                {
                    if (!BindingResolver.TryResolveJson(value.GetString()!, scope, out var json, out _, cache))
                    {
                        failedField = IsSafeName(name) ? name : null;
                        return false;
                    }

                    node = JsonNode.Parse(json);
                }
                else
                {
                    node = JsonNode.Parse(value.GetRawText());
                }

                array.Add(new JsonObject { ["name"] = name, ["type"] = type, ["value"] = node });
            }

            resolvedJson = array.ToJsonString();
            return true;
        }
    }

    /// <summary>Evaluates a bulk step: the rows, then each row's content, reference and reporting fields.</summary>
    /// <param name="properties">The authored node properties (Rows, Content, Reference, ReportingFields, MaxRows).</param>
    /// <param name="scope">What bindings may read (the item of each row is bound on top of it).</param>
    /// <param name="cache">The parse cache of the enclosing resolution, or null to use one private to this call; shared by every row, so a node output read by each row is parsed once.</param>
    /// <returns>The <c>BulkItemsResolved</c> JSON text: the items, or one refusal (see the file header). Never throws.</returns>
    /// <remarks>
    /// Steps:
    /// 1. MaxRows is 1 to 500 (default 500; an unusable value reads as 500 here and is refused by the executor's option check).
    /// 2. Rows must resolve to a non-empty JSON list: a binding is resolved against the scope; text without a binding must itself be a JSON list. Missing, not a list or empty is QUEUE_BULK_ROWS_MISSING;
    ///    more than MaxRows is QUEUE_BULK_TOO_MANY_ROWS (counts only).
    /// 3. Content must be present; the ReportingFields list must be well formed.
    /// 4. For each row (position 1..N): it must be an object; bind it as the loop item (adding _row when it has none), evaluate Content with the mapping evaluator, Reference as text and every field value.
    ///    The first problem is a refusal naming the row position and the field or rule, never a value.
    /// 5. Refuse when the evaluated text passes <see cref="MaxResolvedBytes"/> (QUEUE_BULK_TOO_LARGE).
    /// </remarks>
    public static string Resolve(IReadOnlyDictionary<string, string> properties, BindingScope scope, BindingParseCache? cache = null)
    {
        using var owned = cache is null ? new BindingParseCache() : null;
        cache ??= owned!;
        var max = MaxRowsCeiling;
        if (properties.TryGetValue("MaxRows", out var maxText) && int.TryParse(maxText?.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsedMax) && parsedMax is >= 1 and <= MaxRowsCeiling)
        {
            max = parsedMax;
        }

        if (!TryReadRows(properties, scope, cache, out var rows))
        {
            return Refusal(RowsMissing);
        }

        if (rows.Count > max)
        {
            return new JsonObject { ["error"] = new JsonObject { ["code"] = TooManyRows, ["rows"] = rows.Count, ["max"] = max } }.ToJsonString();
        }

        if (!properties.TryGetValue("Content", out var content) || string.IsNullOrWhiteSpace(content))
        {
            return Refusal(ContentInvalid);
        }

        properties.TryGetValue("Reference", out var reference);
        properties.TryGetValue(ReportingFieldsKey, out var fieldsText);
        if (!string.IsNullOrWhiteSpace(fieldsText) && !TryResolveFields(fieldsText, EmptyScope, out _, out _) && !HasBindings(fieldsText))
        {
            return Refusal(FieldInvalid);
        }

        var items = new JsonArray();
        var bytes = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var position = i + 1;
            if (rows[i] is not JsonObject rowObject)
            {
                return Refusal(RowInvalid, position, rule: "not_object");
            }

            var itemObject = (JsonObject)rowObject.DeepClone();
            if (!itemObject.TryGetPropertyValue("_row", out var own) || own is null || own.GetValueKind() != JsonValueKind.Number)
            {
                itemObject["_row"] = position;
            }

            var rowScope = scope with { Loop = new LoopFrame(itemObject.ToJsonString(), i, rows.Count) };
            if (!MappingEvaluator.TryEvaluate(content, rowScope, out var contentJson, out var contentError, cache))
            {
                return Refusal(RowInvalid, position, field: FieldFromMappingError(contentError), rule: "no_value");
            }

            string? referenceText = null;
            if (!string.IsNullOrWhiteSpace(reference))
            {
                if (!BindingResolver.TryResolveText(reference, rowScope, encode: null, out var resolvedReference, out _, cache))
                {
                    return Refusal(RowInvalid, position, field: "Reference", rule: "no_value");
                }

                referenceText = string.IsNullOrWhiteSpace(resolvedReference) ? null : resolvedReference;
            }

            var fieldsJson = "[]";
            if (!string.IsNullOrWhiteSpace(fieldsText) && !TryResolveFields(fieldsText, rowScope, out fieldsJson, out var failedField, cache))
            {
                return failedField is null ? Refusal(FieldInvalid, position) : Refusal(RowInvalid, position, field: failedField, rule: "no_value");
            }

            var item = new JsonObject
            {
                ["row"] = position,
                ["content"] = JsonNode.Parse(contentJson),
                ["reference"] = referenceText,
                ["fields"] = JsonNode.Parse(fieldsJson),
            };
            bytes += Encoding.UTF8.GetByteCount(item.ToJsonString());
            if (bytes > MaxResolvedBytes)
            {
                return Refusal(TooLarge);
            }

            items.Add(item);
        }

        return new JsonObject { ["items"] = items }.ToJsonString();
    }

    /// <summary>The scope used to check a fields list's shape when nothing is bound.</summary>
    private static readonly BindingScope EmptyScope = new(null, new Dictionary<string, RetainedOutput>(), new Dictionary<string, AssetBindingValue>(), null);

    /// <summary>True when the text holds a binding.</summary>
    private static bool HasBindings(string text) => BindingTemplate.ContainsBinding(text);

    /// <summary>Resolves Rows to a list of JSON nodes; false when it is missing, not a list or empty.</summary>
    private static bool TryReadRows(IReadOnlyDictionary<string, string> properties, BindingScope scope, BindingParseCache cache, out List<JsonNode?> rows)
    {
        rows = new List<JsonNode?>();
        if (!properties.TryGetValue(RowsKey, out var text) || string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string json;
        if (BindingTemplate.ContainsBinding(text))
        {
            if (!BindingResolver.TryResolveJson(text.Trim(), scope, out json, out _, cache))
            {
                return false;
            }
        }
        else
        {
            json = text;
        }

        try
        {
            if (JsonNode.Parse(json) is not JsonArray array || array.Count == 0)
            {
                return false;
            }

            rows.AddRange(array);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Builds one refusal text.</summary>
    private static string Refusal(string code, int? row = null, string? field = null, string? rule = null)
    {
        var error = new JsonObject { ["code"] = code };
        if (row is not null)
        {
            error["row"] = row;
        }

        if (field is not null)
        {
            error["field"] = field;
        }

        if (rule is not null)
        {
            error["rule"] = rule;
        }

        return new JsonObject { ["error"] = error }.ToJsonString();
    }

    /// <summary>Takes the mapping member path out of the evaluator's error (<c>Mapping 'invoice': ...</c>); falls back to "Content". The path is the author's own member name, never a value.</summary>
    private static string FieldFromMappingError(string error)
    {
        const string prefix = "Mapping '";
        if (error.StartsWith(prefix, StringComparison.Ordinal))
        {
            var end = error.IndexOf('\'', prefix.Length);
            if (end > prefix.Length)
            {
                var path = error[prefix.Length..end];
                if (path != "$" && path.Length <= 64 && path.All(c => !char.IsControl(c) && c != '"'))
                {
                    return path;
                }
            }
        }

        return "Content";
    }

    /// <summary>True for a name of letters, digits and underscore (1 to 64), the only kind safe to show.</summary>
    private static bool IsSafeName(string name) => name.Length is >= 1 and <= 64 && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
}
