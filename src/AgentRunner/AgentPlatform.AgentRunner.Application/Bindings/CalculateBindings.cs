// File: CalculateBindings.cs
// How a Calculate step's ("transform.calculate") "Values" text meets the run's data. The expression engine (src/Expressions) tokenizes the text and tells us which
// {{references}} the expressions use (text literals are skipped); this class resolves each of them through the existing BindingResolver and hands the result to the
// node as ONE JSON object under "ValuesResolved": { "<reference text>": { "v": <the value's JSON> } or { "e": "<why it did not resolve>" } }.
//
// WHY NOT SUBSTITUTE INTO THE EXPRESSION TEXT: a resolved value is DATA. The expression engine receives it as a typed value keyed by its reference, so a value that
// looks like an expression (or like another {{reference}}) stays plain text and is never parsed or resolved again. Resolution is single-pass and pure (no I/O, no clock),
// like every other binding in this folder, so the orchestrator can call it inside RunTask and replay is unchanged.
//
// A reference that does not resolve is recorded as data ("e") instead of failing the node here, so the step can fail with the LINE number and a stable reason code
// (MissingValue) like every other Calculate failure. Credential assets are refused by BindingResolver exactly as everywhere else, and their message never carries a value.
// Values may be larger than an ordinary property (a list of up to 10,000 rows), so each is capped at the retained-output size and all of them together at MaxResolvedBytes (512 KB of UTF-8; each value is at most 256 KB, the retained-output size).

using System.Text;
using System.Text.Json;
using AgentPlatform.Expressions.Domain;

namespace AgentPlatform.AgentRunner.Application.Bindings;

/// <summary>Finds and resolves the bindings used by a Calculate step's expressions.</summary>
public static class CalculateBindings
{
    /// <summary>The Calculate node's type id (must match the Studio's registry and the executor).</summary>
    public const string NodeType = "transform.calculate";

    /// <summary>The property holding the lines ("Values to calculate").</summary>
    public const string ValuesKey = "Values";

    /// <summary>Largest total size of all resolved binding values handed to one Calculate step, in UTF-8 bytes (security review S6 and S7: bytes, not characters; lowered from 1 MB to 512 KB).</summary>
    public const int MaxResolvedBytes = 512 * 1024;

    /// <summary>Every binding reference the expressions use, parsed (a reference that does not parse as a binding path is left out here and is reported when it is resolved).</summary>
    /// <param name="values">The "Values" text.</param>
    /// <returns>The references in order of appearance, one per use.</returns>
    /// <remarks>Steps: ask the engine for the references (it skips text literals); parse each as a binding; keep the ones that parse.</remarks>
    public static IReadOnlyList<BindingReference> FindReferences(string? values)
    {
        var found = new List<BindingReference>();
        foreach (var use in ExpressionEngine.FindBindings(values))
        {
            found.AddRange(BindingResolver.FindReferences("{{" + use.Reference + "}}"));
        }

        return found;
    }

    /// <summary>Resolves every reference the expressions use into the "ValuesResolved" JSON object.</summary>
    /// <param name="values">The "Values" text.</param>
    /// <param name="scope">What bindings may read.</param>
    /// <param name="resolvedJson">The JSON object, or null when the expressions use no bindings.</param>
    /// <param name="cache">The parse cache of the enclosing resolution, or null to use one private to this step.</param>
    /// <returns>True when there is something to hand to the node (at least one reference).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Ask the engine for the references with their text; distinct texts are resolved once. More than ExpressionLimits.MaxReferences (64) distinct texts: resolve nothing and return "{}" (fail closed; the node then fails with TooManyReferences and the line).
    /// 2. Parse each as a binding path; resolve it through BindingResolver (keeping JSON types) with the larger per-value cap; a failure is recorded as { "e": message }.
    /// 3. Stop adding values once the total reaches MaxResolvedBytes, measured in UTF-8 bytes of the values, the property names and the "e" messages (the rest are recorded as not resolved), so activity input stays bounded (security review H4).
    /// </remarks>
    public static bool TryResolve(string? values, BindingScope scope, out string? resolvedJson, BindingParseCache? cache = null)
    {
        resolvedJson = null;
        var texts = ExpressionEngine.FindBindings(values).Select(u => u.Reference).Distinct(StringComparer.Ordinal).ToList();
        if (texts.Count == 0)
        {
            return false;
        }

        if (texts.Count > ExpressionLimits.MaxReferences)
        {
            // Fail closed (security review N1): resolve nothing, so no node output is parsed. The step still fails, with the line number: the node's own parse reports TooManyReferences.
            resolvedJson = "{}";
            return true;
        }

        // One parse cache for the whole step: up to 64 references usually read the same few node outputs, so each output is parsed once, and every document is disposed on return.
        using var owned = cache is null ? new BindingParseCache() : null;
        cache ??= owned!;
        using var stream = new MemoryStream();
        var total = 0;
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var text in texts)
            {
                total += Encoding.UTF8.GetByteCount(text);
                writer.WritePropertyName(text);
                writer.WriteStartObject();
                if (!TryResolveOne(text, scope, cache, out var json, out var error))
                {
                    total += Encoding.UTF8.GetByteCount(error);
                    writer.WriteString("e", error);
                }
                else if (total + Encoding.UTF8.GetByteCount(json) > MaxResolvedBytes)
                {
                    var tooLarge = $"{{{{{text}}}}}: the values of this step together are larger than {MaxResolvedBytes} bytes.";
                    total += Encoding.UTF8.GetByteCount(tooLarge);
                    writer.WriteString("e", tooLarge);
                }
                else
                {
                    total += Encoding.UTF8.GetByteCount(json);
                    writer.WritePropertyName("v");
                    writer.WriteRawValue(json);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        resolvedJson = Encoding.UTF8.GetString(stream.ToArray());
        return true;
    }

    /// <summary>Resolves one reference to the raw JSON of its value.</summary>
    /// <param name="text">The reference text between the braces.</param>
    /// <param name="scope">What bindings may read.</param>
    /// <param name="cache">The step's parse cache (the raw JSON is read out before it is disposed).</param>
    /// <param name="json">The value's raw JSON on success ("null" otherwise).</param>
    /// <param name="error">The reason it did not resolve (never a value).</param>
    /// <returns>True when the reference resolved.</returns>
    /// <remarks>Steps: wrap the text as a binding and require exactly one reference; evaluate it through BindingResolver with the retained-output cap (256 KB); take the value's raw JSON.</remarks>
    private static bool TryResolveOne(string text, BindingScope scope, BindingParseCache cache, out string json, out string error)
    {
        json = "null";
        if (!BindingTemplate.TryParse("{{" + text + "}}", out var template, out error) || !template.IsSingleReference)
        {
            error = string.IsNullOrEmpty(error) ? $"{{{{{text}}}}}: this is not a valid binding." : error;
            return false;
        }

        if (!BindingResolver.TryEvaluate(template.Segments[0].Reference!, scope, cache, out var element, out error, BindingResolver.MaxRetainedOutputBytes))
        {
            return false;
        }

        json = element.GetRawText();
        return true;
    }
}
