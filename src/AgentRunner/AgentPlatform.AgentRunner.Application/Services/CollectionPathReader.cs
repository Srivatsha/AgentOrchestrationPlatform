// File: CollectionPathReader.cs
// Resolves a simple dotted property path (e.g. "result.items" or "orders[0].lines") against a JSON
// document and returns the JSON array it points at. Deliberately NOT an expression language - the
// for-each node's collection source is "a property path" and nothing more; a later data-mapping
// feature owns anything richer. Pure and deterministic, so it is safe to call from the
// orchestrator body.

using System.Text.Json;

namespace AgentPlatform.AgentRunner.Application.Services;

/// <summary>Extracts the elements of a JSON array addressed by a dotted path.</summary>
public static class CollectionPathReader
{
    /// <summary>
    /// Resolves <paramref name="path"/> inside <paramref name="json"/> and returns each array
    /// element as raw JSON text.
    /// </summary>
    /// <param name="json">The document to read (a prior node's output, or the run input).</param>
    /// <param name="path">Dotted path; segments may carry an <c>[n]</c> index. Empty means the document root itself.</param>
    /// <param name="items">On success, each element's raw JSON, in order.</param>
    /// <param name="error">On failure, a human-readable reason (shown as the node's failure message).</param>
    /// <returns>True when the path resolved to a JSON array.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Reject an absent/blank document (nothing to iterate is an error, not an empty loop - a
    ///    silently skipped loop would hide a mis-wired graph).
    /// 2. Walk each path segment: property lookup on objects, then any trailing [n] indexers on arrays.
    /// 3. Require the final element to be an array; copy each element out as raw text so the
    ///    result does not depend on the lifetime of the parsed JsonDocument.
    /// </remarks>
    public static bool TryReadArray(string? json, string? path, out IReadOnlyList<string> items, out string error)
    {
        items = Array.Empty<string>();
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "There is no JSON document to read the collection from.";
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var current = document.RootElement;

            foreach (var rawSegment in (path ?? string.Empty).Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var name = rawSegment;
                var indexes = new List<int>();
                var bracket = rawSegment.IndexOf('[');
                if (bracket >= 0)
                {
                    name = rawSegment[..bracket];
                    foreach (var part in rawSegment[bracket..].Split(new[] { '[', ']' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (!int.TryParse(part, out var index) || index < 0)
                        {
                            error = $"Path segment '{rawSegment}' has an invalid array index.";
                            return false;
                        }

                        indexes.Add(index);
                    }
                }

                if (name.Length > 0)
                {
                    if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(name, out current))
                    {
                        error = $"Path '{path}' does not resolve: no property '{name}'.";
                        return false;
                    }
                }

                foreach (var index in indexes)
                {
                    if (current.ValueKind != JsonValueKind.Array || index >= current.GetArrayLength())
                    {
                        error = $"Path '{path}' does not resolve: index [{index}] is out of range.";
                        return false;
                    }

                    current = current[index];
                }
            }

            if (current.ValueKind != JsonValueKind.Array)
            {
                error = $"Path '{path}' resolves to a JSON {current.ValueKind}, not an array.";
                return false;
            }

            items = current.EnumerateArray().Select(e => e.GetRawText()).ToList();
            return true;
        }
        catch (JsonException ex)
        {
            error = $"The source is not valid JSON: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Builds the payload each loop-body iteration receives as its "previous output":
    /// <c>{"item": ..., "index": i, "count": n}</c>, with the item's own top-level properties also
    /// surfaced at the root when the item is an object (never overriding item/index/count) so a
    /// decision node - which reads only top-level fields - can branch on an item's field directly.
    /// </summary>
    /// <param name="itemJson">The raw JSON of the current item.</param>
    /// <param name="index">Zero-based position.</param>
    /// <param name="count">Total number of items being iterated.</param>
    public static string BuildItemPayload(string itemJson, int index, int count)
    {
        using var item = JsonDocument.Parse(itemJson);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            if (item.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in item.RootElement.EnumerateObject())
                {
                    if (property.Name is "item" or "index" or "count")
                    {
                        continue;
                    }

                    property.WriteTo(writer);
                }
            }

            writer.WritePropertyName("item");
            item.RootElement.WriteTo(writer);
            writer.WriteNumber("index", index);
            writer.WriteNumber("count", count);
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
