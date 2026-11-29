// File: QueueResultReader.cs
// Reads the result a performer run DECLARED for its queue item (build-queue-dispatch, brief D6, threat note QD-C14 and amendment QD-A07). Pure: no I/O.
// The terminal (End) node with a Result mapping outputs exactly { "queueItemResult": { ... } } as the run's last node output. This reader looks ONLY at that member, never at a
// "result" member: agent outputs already carry a top-level "result", and a carried-forward agent or HTTP output must never land on the item without the author asking for it.
//   - The run output (execution.RunOutputs) is the Runner's WorkflowRunOutput JSON; its last node output sits in its "outputPayloadJson" member, as a string holding JSON (an object
//     is also accepted).
//   - queueItemResult must be a JSON object: nesting at most 8 deep, at most 16 KiB (measured before and after redaction). A value that is not an object, nests deeper, or cannot be
//     parsed is RESULT_INVALID; one over the cap is RESULT_TOO_LARGE. Neither is cut short: the item then stores {"runId","attempt","resultError":"<code>"} and no result.
//   - The secrets-only filter (emails kept, secrets masked; the full run-text filter is for failure text only) is applied to every string VALUE and every property NAME at every depth; control characters (other than a line feed) and bidi or zero-width
//     characters are removed from every string, so a result can neither hide text nor reorder it when it is displayed.
//   - No queueItemResult member at all: nothing is stored beyond {"runId","attempt"}, exactly as before this feature.

using System.Text;
using System.Text.Json;

namespace AgentPlatform.QueueConsumer.Application;

/// <summary>The outcome of reading a run's declared queue item result.</summary>
/// <param name="ResultJson">The redacted, compact result object, or null.</param>
/// <param name="ResultError">RESULT_TOO_LARGE or RESULT_INVALID when a result was declared but cannot be stored, else null.</param>
public sealed record QueueItemResultReading(string? ResultJson, string? ResultError);

/// <summary>Reads the declared result of a performer run.</summary>
public static class QueueResultReader
{
    /// <summary>The member of the End step's output that holds the declared result.</summary>
    public const string ResultMember = "queueItemResult";

    /// <summary>Largest stored result in UTF-8 bytes.</summary>
    public const int MaxResultBytes = 16 * 1024;

    /// <summary>Deepest allowed nesting (the result object itself is depth 1).</summary>
    public const int MaxResultDepth = 8;

    /// <summary>Error code stored when the result is over the cap.</summary>
    public const string TooLarge = "RESULT_TOO_LARGE";

    /// <summary>Error code stored when the result is not a usable JSON object.</summary>
    public const string Invalid = "RESULT_INVALID";

    /// <summary>Reads the declared result out of a finished run's recorded output.</summary>
    /// <param name="runOutputJson">The run's recorded output (the Runner's WorkflowRunOutput JSON).</param>
    /// <param name="sharedFilter">The secrets-only redaction filter for item data (emails kept), or null in a host without it.</param>
    /// <returns>The reading; both members null when the run declared no result.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Find the last node's output inside the run output (string holding JSON, or an object); nothing readable means no declared result.
    /// 2. Look for the queueItemResult member only; absent means no declared result.
    /// 3. Refuse a value that is not an object or is deeper than 8 (RESULT_INVALID) and a raw result over 16 KiB (RESULT_TOO_LARGE).
    /// 4. Rewrite the object compactly, redacting every string value and property name and stripping control and bidi characters.
    /// 5. Refuse a rewritten result over 16 KiB.
    /// </remarks>
    public static QueueItemResultReading Read(string? runOutputJson, Func<string, string>? sharedFilter)
    {
        if (string.IsNullOrWhiteSpace(runOutputJson))
        {
            return new QueueItemResultReading(null, null);
        }

        try
        {
            using var outer = JsonDocument.Parse(runOutputJson);
            if (!TryGet(outer.RootElement, "outputPayloadJson", out var payload))
            {
                return new QueueItemResultReading(null, null);
            }

            JsonDocument? inner = null;
            try
            {
                var node = payload;
                if (payload.ValueKind == JsonValueKind.String)
                {
                    if (string.IsNullOrWhiteSpace(payload.GetString()))
                    {
                        return new QueueItemResultReading(null, null);
                    }

                    inner = JsonDocument.Parse(payload.GetString()!);
                    node = inner.RootElement;
                }

                if (!TryGet(node, ResultMember, out var declared))
                {
                    return new QueueItemResultReading(null, null);
                }

                return Rewrite(declared, sharedFilter);
            }
            catch (JsonException)
            {
                // The last node's output is not JSON (or nests past the parser's limit). If it names the declared member it is a declared result we cannot read: RESULT_INVALID.
                // Otherwise it cannot hold the declared member, so nothing was declared.
                return payload.ValueKind == JsonValueKind.String && payload.GetString()!.Contains(ResultMember, StringComparison.OrdinalIgnoreCase)
                    ? new QueueItemResultReading(null, Invalid)
                    : new QueueItemResultReading(null, null);
            }
            finally
            {
                inner?.Dispose();
            }
        }
        catch (JsonException)
        {
            return new QueueItemResultReading(null, null);
        }
    }

    /// <summary>Validates and rewrites the declared result object.</summary>
    private static QueueItemResultReading Rewrite(JsonElement declared, Func<string, string>? sharedFilter)
    {
        if (declared.ValueKind != JsonValueKind.Object || Depth(declared) > MaxResultDepth)
        {
            return new QueueItemResultReading(null, Invalid);
        }

        if (Encoding.UTF8.GetByteCount(declared.GetRawText()) > MaxResultBytes)
        {
            return new QueueItemResultReading(null, TooLarge);
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            WriteClean(writer, declared, sharedFilter);
        }

        return stream.Length > MaxResultBytes
            ? new QueueItemResultReading(null, TooLarge)
            : new QueueItemResultReading(Encoding.UTF8.GetString(stream.ToArray()), null);
    }

    /// <summary>Writes an element with every string value and property name redacted and cleaned.</summary>
    private static void WriteClean(Utf8JsonWriter writer, JsonElement element, Func<string, string>? filter)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    // Two names that clean to the same text would make a duplicate member; the later one is dropped rather than written twice.
                    var name = Clean(property.Name, filter);
                    if (names.Add(name))
                    {
                        writer.WritePropertyName(name);
                        WriteClean(writer, property.Value, filter);
                    }
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteClean(writer, item, filter);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(Clean(element.GetString() ?? string.Empty, filter));
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }

    /// <summary>Applies the shared filter, then removes control (except line feed), bidi and zero-width characters.</summary>
    private static string Clean(string text, Func<string, string>? filter)
    {
        var filtered = filter is null ? text : filter(text);
        var builder = new StringBuilder(filtered.Length);
        foreach (var c in filtered)
        {
            if ((char.IsControl(c) && c != '\n') || AgentPlatform.QueuesService.Domain.Dispatch.QueueDispatchRules.IsBidiOrInvisible(c))
            {
                continue;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>The nesting depth of an element (a scalar is 0, an empty object or array is 1).</summary>
    private static int Depth(JsonElement element)
    {
        var deepest = 0;
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                deepest = Math.Max(deepest, Depth(property.Value));
            }

            return deepest + 1;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                deepest = Math.Max(deepest, Depth(item));
            }

            return deepest + 1;
        }

        return 0;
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
