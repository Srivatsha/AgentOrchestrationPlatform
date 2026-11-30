// File: BindingResolver.cs
// Resolves parsed bindings against a BindingScope. PURE: no I/O, no clock, no randomness, no
// logging - the orchestrator calls it from inside RunTask, so it must give the same answer on every
// replay for the same recorded history. (Asset values are fetched by an activity beforehand and
// handed in through the scope; this class never reaches outside memory.)
//
// RULES THAT MATTER
//  * A missing path is an ERROR with a message naming the reference and the first step that failed.
//    Never an empty string, never a default - a silently empty URL or message is how a mis-wired
//    workflow ends up calling the wrong endpoint.
//  * A resolved value is inserted VERBATIM and is never re-scanned: a node output that happens to
//    contain "{{assets.X}}" stays literal text. Resolution is single-pass, so data cannot smuggle in
//    new references (no second-order injection).
//  * Credential assets can NEVER be resolved to a value. The scope only ever carries a pointer-kind
//    entry for them (see AssetBindingValue) and this class turns any reference to one into an error,
//    so a secret cannot flow into a property, an output, a log line or an LLM prompt through here.
//  * Walking INTO a JSON string tries to parse that string as JSON for the next step. HTTP/LLM nodes
//    return their payload as a string field (e.g. {"body":"{\"rate\":1.2}"}), and without this an
//    author could never write nodes.fetch.output.body.rate.
//  * Property names match exactly first, then case-insensitively when that is unambiguous, because
//    the Studio documents output fields in PascalCase while connectors emit camelCase.
//  * Sizes are capped (per resolved value and per output) to bound orchestration state and the
//    activity payloads recorded in DTF history.

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AgentPlatform.AgentRunner.Application.Bindings;

/// <summary>How an asset lookup came out, as handed to the resolver.</summary>
public enum AssetBindingKind
{
    /// <summary>A plain value asset (Text/Integer/Bool/Json); <see cref="AssetBindingValue.ValueJson"/> holds it.</summary>
    Value,

    /// <summary>A credential pointer: deliberately carries no value, and cannot be bound into a property.</summary>
    Credential,

    /// <summary>No such asset at project or tenant scope.</summary>
    Missing
}

/// <summary>One looked-up asset. Serializable (it rides in a DTF activity result).</summary>
/// <param name="Kind">What kind of lookup result this is.</param>
/// <param name="ValueJson">The value as raw JSON for <see cref="AssetBindingKind.Value"/>; always null otherwise.</param>
/// <param name="IsSecret">True when the value comes from a secret Text asset (build-asset-secrets). Optional and
/// trailing, so a history recorded before this field existed still deserializes (it reads as false). Purely
/// informational: orchestration code never branches on it, so the DTF commands are identical either way. The
/// Gateway reads it from the recorded activity result to withhold the value in step details.</param>
public sealed record AssetBindingValue(AssetBindingKind Kind, string? ValueJson, bool IsSecret = false);

/// <summary>The data a binding can reach at one point of a run.</summary>
/// <param name="InputJson">The run's input payload, or null.</param>
/// <param name="NodeOutputs">Retained node outputs by node id. An entry with a null Json means the node ran but produced nothing.</param>
/// <param name="Assets">Looked-up assets by name; absent name means "not looked up" (treated as missing).</param>
/// <param name="Loop">The innermost enclosing for-each frame, or null outside a loop body.</param>
public sealed record BindingScope(
    string? InputJson,
    IReadOnlyDictionary<string, RetainedOutput> NodeOutputs,
    IReadOnlyDictionary<string, AssetBindingValue> Assets,
    LoopFrame? Loop);

/// <summary>A node output kept for later bindings.</summary>
/// <param name="Json">The output JSON (null if the node produced none, or it was too large to retain).</param>
/// <param name="TooLarge">True when the output exceeded <see cref="BindingResolver.MaxRetainedOutputBytes"/> and was dropped.</param>
/// <param name="Bytes">The original size, for the error message.</param>
public sealed record RetainedOutput(string? Json, bool TooLarge, int Bytes);

/// <summary>The current for-each element.</summary>
/// <param name="ItemJson">The element as raw JSON.</param>
/// <param name="Index">Zero-based index.</param>
/// <param name="Count">Total iterations.</param>
public sealed record LoopFrame(string ItemJson, int Index, int Count);

/// <summary>Evaluates binding templates.</summary>
public static class BindingResolver
{
    /// <summary>Largest node output retained for later bindings (bounds orchestration memory).</summary>
    public const int MaxRetainedOutputBytes = 256 * 1024;

    /// <summary>Largest single resolved value inserted into a property.</summary>
    public const int MaxResolvedValueBytes = 64 * 1024;

    /// <summary>
    /// Resolves a property value to text: literals are kept, each reference is replaced by its value
    /// (strings raw, numbers/booleans as JSON text, objects/arrays as compact JSON).
    /// </summary>
    /// <param name="text">The raw property value.</param>
    /// <param name="scope">What bindings may read.</param>
    /// <param name="result">The resolved text on success.</param>
    /// <param name="error">An author-readable message on failure.</param>
    /// <returns>True on success. Text without "{{" is returned unchanged.</returns>
    public static bool TryResolveText(string text, BindingScope scope, out string result, out string error) =>
        TryResolveText(text, scope, encode: null, out result, out error);

    /// <summary>
    /// Resolves a property value to text like <see cref="TryResolveText(string, BindingScope, out string, out string)"/>, passing each INSERTED value (never the author's own literal text) through
    /// <paramref name="encode"/> first. The Send email step uses it to HTML-encode bindings placed in an HTML body, so a value from data can never form a tag or an attribute.
    /// </summary>
    /// <param name="text">The raw property value.</param>
    /// <param name="scope">What bindings may read.</param>
    /// <param name="encode">The encoder applied to each inserted value, or null for none.</param>
    /// <param name="result">The resolved text on success.</param>
    /// <param name="error">An author-readable message on failure.</param>
    /// <param name="cache">The parse cache of the enclosing resolution, or null to use one private to this call (disposed before returning).</param>
    /// <returns>True on success. Text without "{{" is returned unchanged.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Return unchanged text that has no binding; refuse text whose template does not parse.
    /// 2. Use the caller's parse cache, or open one private to this call so each node output is parsed once however many references read it.
    /// 3. Evaluate each reference against the cache, read its text out (before any disposal), and append it, encoded when asked.
    /// </remarks>
    public static bool TryResolveText(string text, BindingScope scope, Func<string, string>? encode, out string result, out string error, BindingParseCache? cache = null)
    {
        result = text;
        error = string.Empty;

        if (!BindingTemplate.ContainsBinding(text))
        {
            return true;
        }

        if (!BindingTemplate.TryParse(text, out var template, out error))
        {
            return false;
        }

        using var owned = cache is null ? new BindingParseCache() : null;
        cache ??= owned!;

        var builder = new StringBuilder();
        foreach (var segment in template.Segments)
        {
            if (segment.Literal is not null)
            {
                builder.Append(segment.Literal);
                continue;
            }

            if (!TryEvaluate(segment.Reference!, scope, cache, out var value, out error))
            {
                return false;
            }

            var inserted = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
            builder.Append(encode is null || inserted is null ? inserted : encode(inserted));
        }

        result = builder.ToString();
        return true;
    }

    /// <summary>
    /// Resolves a value to JSON for the data-transform node: a value that is exactly one reference
    /// keeps its JSON type (a number stays a number, an object stays an object); anything else
    /// becomes a JSON string of the interpolated text.
    /// </summary>
    /// <param name="text">The raw expression.</param>
    /// <param name="scope">What bindings may read.</param>
    /// <param name="json">Raw JSON on success.</param>
    /// <param name="error">An author-readable message on failure.</param>
    /// <param name="cache">The parse cache of the enclosing resolution, or null to use one private to this call.</param>
    /// <remarks>
    /// Steps:
    /// 1. A value that is exactly one reference: evaluate it against the cache (own or the caller's) and return its raw JSON.
    /// 2. Anything else: interpolate it as text (sharing the same cache) and return the text as a JSON string.
    /// </remarks>
    public static bool TryResolveJson(string text, BindingScope scope, out string json, out string error, BindingParseCache? cache = null)
    {
        json = "null";
        error = string.Empty;

        if (BindingTemplate.ContainsBinding(text)
            && BindingTemplate.TryParse(text.Trim(), out var template, out _)
            && template.IsSingleReference)
        {
            using var owned = cache is null ? new BindingParseCache() : null;
            if (!TryEvaluate(template.Segments[0].Reference!, scope, cache ?? owned!, out var value, out error))
            {
                return false;
            }

            json = value.GetRawText();
            return true;
        }

        if (!TryResolveText(text, scope, encode: null, out var resolved, out error, cache))
        {
            return false;
        }

        json = JsonSerializer.Serialize(resolved);
        return true;
    }

    /// <summary>
    /// Evaluates one reference to a JSON element. The returned element is backed by a document owned by
    /// <paramref name="cache"/>: it stays valid until the cache is disposed, so the caller must read what it needs
    /// (raw text, a string) before then. Every document is disposed with the cache; none is left to the finalizer.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Pick the root JSON for the reference (input, node output, asset value, loop item); refuse the cases that have none.
    /// 2. Parse the root through the cache, so the same output is parsed once per resolution however many references read it.
    /// 3. Walk the path; a JSON string met on the way is parsed through the cache too.
    /// 4. Refuse null and over-size values; return the element.
    /// </remarks>
    internal static bool TryEvaluate(BindingReference reference, BindingScope scope, BindingParseCache cache, out JsonElement value, out string error, int maxValueBytes = MaxResolvedValueBytes)
    {
        value = default;
        error = string.Empty;
        var label = "{{" + reference.Text + "}}";

        string? rootJson;
        switch (reference.Root)
        {
            case BindingRoot.Input:
                if (string.IsNullOrWhiteSpace(scope.InputJson))
                {
                    error = $"{label}: the workflow run has no input payload.";
                    return false;
                }

                rootJson = scope.InputJson;
                break;

            case BindingRoot.Node:
                if (!scope.NodeOutputs.TryGetValue(reference.Id!, out var retained))
                {
                    error = $"{label}: node '{reference.Id}' has not run yet on this path (or does not exist), so it has no output to read.";
                    return false;
                }

                if (retained.TooLarge)
                {
                    error = $"{label}: node '{reference.Id}' produced {retained.Bytes} bytes, above the {MaxRetainedOutputBytes}-byte limit for outputs that later nodes can reference.";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(retained.Json))
                {
                    error = $"{label}: node '{reference.Id}' produced no output.";
                    return false;
                }

                rootJson = retained.Json;
                break;

            case BindingRoot.Asset:
                if (!scope.Assets.TryGetValue(reference.Id!, out var asset) || asset.Kind == AssetBindingKind.Missing)
                {
                    error = $"{label}: no asset named '{reference.Id}' exists for this project or tenant.";
                    return false;
                }

                if (asset.Kind == AssetBindingKind.Credential)
                {
                    // Deliberately says nothing about the pointer's target/scope: even the pointer is not echoed.
                    error = $"{label}: '{reference.Id}' is a credential asset. Credentials are never inserted into values; select it as a node's credential scope instead.";
                    return false;
                }

                rootJson = asset.ValueJson;
                break;

            case BindingRoot.Item:
                if (scope.Loop is null)
                {
                    error = $"{label}: 'item' is only available inside the body of a for-each node.";
                    return false;
                }

                rootJson = scope.Loop.ItemJson;
                break;

            case BindingRoot.Index:
            case BindingRoot.Count:
                if (scope.Loop is null)
                {
                    error = $"{label}: '{reference.Text}' is only available inside the body of a for-each node.";
                    return false;
                }

                value = cache.ParseContent((reference.Root == BindingRoot.Index ? scope.Loop.Index : scope.Loop.Count).ToString(CultureInfo.InvariantCulture));
                return true;

            default:
                error = $"{label}: unsupported binding root.";
                return false;
        }

        // A non-JSON output (e.g. a plain string) can still be referenced as a whole: the cache wraps it as a JSON string.
        var current = cache.ParseRoot(rootJson ?? "null");

        var walked = reference.Root switch
        {
            BindingRoot.Node => $"nodes.{reference.Id}.output",
            BindingRoot.Asset => $"assets.{reference.Id}",
            _ => reference.Root.ToString().ToLowerInvariant()
        };

        foreach (var step in reference.Steps)
        {
            // Look inside a JSON string once (HTTP bodies, LLM replies carry JSON as text).
            if (current.ValueKind == JsonValueKind.String)
            {
                try
                {
                    current = cache.ParseContent(current.GetString() ?? string.Empty);
                }
                catch (JsonException)
                {
                    error = $"{label}: '{walked}' is text that is not JSON, so it has no '{Describe(step)}'.";
                    return false;
                }
            }

            if (step.Name is not null)
            {
                if (current.ValueKind != JsonValueKind.Object || !TryGetProperty(current, step.Name, out current))
                {
                    error = $"{label}: '{walked}' has no property '{step.Name}'.";
                    return false;
                }

                walked += "." + step.Name;
            }
            else
            {
                var index = step.Index!.Value;
                if (current.ValueKind != JsonValueKind.Array || index >= current.GetArrayLength())
                {
                    error = $"{label}: '{walked}' has no element [{index}].";
                    return false;
                }

                current = current[index];
                walked += $"[{index}]";
            }
        }

        if (current.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            error = $"{label}: '{walked}' is null.";
            return false;
        }

        var raw = current.GetRawText();
        if (Encoding.UTF8.GetByteCount(raw) > maxValueBytes)
        {
            error = $"{label}: the value is larger than {maxValueBytes} bytes and cannot be inserted into a property.";
            return false;
        }

        value = current;
        return true;
    }

    /// <summary>Exact property match first, then a unique case-insensitive one.</summary>
    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
        {
            return true;
        }

        var matches = obj.EnumerateObject().Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 1)
        {
            value = matches[0].Value;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>Renders one path step for an error message, so the message names the exact reference that failed.</summary>
    private static string Describe(PathStep step) => step.Name ?? $"[{step.Index}]";

    /// <summary>Builds the retained form of a node output, dropping (but flagging) one that is too large.</summary>
    /// <param name="outputJson">The node's output JSON, or null.</param>
    public static RetainedOutput Retain(string? outputJson)
    {
        if (outputJson is null)
        {
            return new RetainedOutput(null, false, 0);
        }

        var bytes = Encoding.UTF8.GetByteCount(outputJson);
        return bytes > MaxRetainedOutputBytes ? new RetainedOutput(null, true, bytes) : new RetainedOutput(outputJson, false, bytes);
    }

    /// <summary>Every reference found in <paramref name="text"/> (empty when it has none or does not parse).</summary>
    /// <param name="text">A property value.</param>
    public static IReadOnlyList<BindingReference> FindReferences(string? text)
    {
        if (!BindingTemplate.ContainsBinding(text) || !BindingTemplate.TryParse(text!, out var template, out _))
        {
            return Array.Empty<BindingReference>();
        }

        return template.References.ToList();
    }
}
