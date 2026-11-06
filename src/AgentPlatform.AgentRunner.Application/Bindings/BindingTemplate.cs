// File: BindingTemplate.cs
// The parser for the data-flow binding syntax authors put inside node property values:
//
//     {{input.amount}}                         a field of the workflow run's input payload
//     {{nodes.fetch_xe.output.body}}           a field of an earlier node's output
//     {{assets.ApiBaseUrl}}                    a (non-credential) project/tenant asset
//     {{item.sku}}  {{index}}  {{count}}       the current element inside a for-each body
//
// WHY A TINY GRAMMAR AND NOT AN EXPRESSION LANGUAGE: a binding is a *reference*, never code. The
// grammar below admits only a root keyword followed by dotted names and [n] indexes. There are no
// operators, function calls, quotes, pipes or arithmetic, so there is nothing to eval and nothing
// an attacker-controlled string could execute - "injection-shaped" input simply fails to parse.
// Pure and allocation-light so it is safe to call from the deterministic orchestrator body, and
// mirrored field-for-field by the Studio's TypeScript parser (frontend .../dataMapping/bindingSyntax.ts);
// the shared contract is pinned by BindingTemplateTests on this side and bindingSyntax.test.ts there.
//
// GRAMMAR
//   template  := (literal | "{{" ws reference ws "}}")*
//   reference := "input" path | "item" path | "index" | "count"
//              | "nodes" "." id "." "output" path | "assets" "." id path
//   path      := ( "." name | "[" digits "]" )*
//   name      := [A-Za-z_][A-Za-z0-9_]*          id := [A-Za-z0-9_-]+
// ESCAPE: a backslash before the opening braces produces a literal "{{" (so a message can contain
// mustache text). Text that does not contain "{{" at all is returned untouched by every caller, so
// existing property values are unchanged.

using System.Globalization;
using System.Text;

namespace AgentPlatform.AgentRunner.Application.Bindings;

/// <summary>What a binding reference is rooted at.</summary>
public enum BindingRoot
{
    /// <summary>The workflow run's input payload.</summary>
    Input,

    /// <summary>The output of a previously executed node, addressed by node id.</summary>
    Node,

    /// <summary>A named asset (project value overrides tenant value).</summary>
    Asset,

    /// <summary>The current element of the innermost enclosing for-each.</summary>
    Item,

    /// <summary>The zero-based index of the current for-each iteration.</summary>
    Index,

    /// <summary>The total number of iterations of the enclosing for-each.</summary>
    Count
}

/// <summary>One step of a path into a JSON value: a property name or an array index.</summary>
/// <param name="Name">Property name, or null for an index step.</param>
/// <param name="Index">Array index, or null for a name step.</param>
public readonly record struct PathStep(string? Name, int? Index);

/// <summary>A parsed double-brace reference.</summary>
/// <param name="Root">What the reference is rooted at.</param>
/// <param name="Id">The node id (Node) or asset name (Asset); null otherwise.</param>
/// <param name="Steps">The path below the root, in order.</param>
/// <param name="Text">The canonical text of the reference (without braces) for error messages.</param>
public sealed record BindingReference(BindingRoot Root, string? Id, IReadOnlyList<PathStep> Steps, string Text);

/// <summary>A literal run of text or a reference; exactly one of the two is set.</summary>
/// <param name="Literal">Literal text (escapes already applied), or null.</param>
/// <param name="Reference">A reference, or null.</param>
public sealed record BindingSegment(string? Literal, BindingReference? Reference);

/// <summary>A parsed property value: literals interleaved with references.</summary>
public sealed class BindingTemplate
{
    /// <summary>Longest template accepted, so a hostile or accidental megabyte of braces cannot burn orchestrator CPU.</summary>
    public const int MaxTemplateLength = 16_384;

    /// <summary>Most references one template may hold.</summary>
    public const int MaxReferences = 64;

    /// <summary>Longest path (steps) one reference may carry.</summary>
    public const int MaxPathSteps = 16;

    /// <summary>Private so a template can only come from parsing, which is what guarantees every reference in it is valid.</summary>
    private BindingTemplate(IReadOnlyList<BindingSegment> segments) => Segments = segments;

    /// <summary>The segments in order.</summary>
    public IReadOnlyList<BindingSegment> Segments { get; }

    /// <summary>Every reference, in order.</summary>
    public IEnumerable<BindingReference> References => Segments.Where(s => s.Reference is not null).Select(s => s.Reference!);

    /// <summary>True when the whole template is exactly one reference with nothing around it (the "typed" case that keeps a JSON value's type).</summary>
    public bool IsSingleReference => Segments.Count == 1 && Segments[0].Reference is not null;

    /// <summary>True when <paramref name="text"/> contains the opening marker and therefore needs parsing at all.</summary>
    /// <param name="text">A property value.</param>
    public static bool ContainsBinding(string? text) => text is not null && text.Contains("{{", StringComparison.Ordinal);

    /// <summary>Parses <paramref name="text"/>.</summary>
    /// <param name="text">The raw property value.</param>
    /// <param name="template">The parsed template on success.</param>
    /// <param name="error">An author-readable reason on failure.</param>
    /// <returns>True when the text is a well-formed template.</returns>
    public static bool TryParse(string text, out BindingTemplate template, out string error)
    {
        template = new BindingTemplate(Array.Empty<BindingSegment>());
        error = string.Empty;

        if (text.Length > MaxTemplateLength)
        {
            error = $"The value is {text.Length} characters long; bindings are only supported in values up to {MaxTemplateLength}.";
            return false;
        }

        var segments = new List<BindingSegment>();
        var literal = new StringBuilder();
        var referenceCount = 0;
        var i = 0;

        while (i < text.Length)
        {
            if (text[i] == '\\' && i + 2 < text.Length && text[i + 1] == '{' && text[i + 2] == '{')
            {
                literal.Append("{{");
                i += 3;
                continue;
            }

            if (text[i] == '{' && i + 1 < text.Length && text[i + 1] == '{')
            {
                var close = text.IndexOf("}}", i + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    error = $"Unterminated opening braces at position {i}: a binding must end with closing braces.";
                    return false;
                }

                if (++referenceCount > MaxReferences)
                {
                    error = $"A value may hold at most {MaxReferences} bindings.";
                    return false;
                }

                var inner = text.Substring(i + 2, close - i - 2).Trim();
                if (!TryParseReference(inner, out var reference, out var referenceError))
                {
                    error = $"Invalid binding '{inner}': {referenceError}";
                    return false;
                }

                if (literal.Length > 0)
                {
                    segments.Add(new BindingSegment(literal.ToString(), null));
                    literal.Clear();
                }

                segments.Add(new BindingSegment(null, reference));
                i = close + 2;
                continue;
            }

            literal.Append(text[i]);
            i++;
        }

        if (literal.Length > 0)
        {
            segments.Add(new BindingSegment(literal.ToString(), null));
        }

        template = new BindingTemplate(segments);
        return true;
    }

    /// <summary>Parses the text between the braces into a reference. Hand-written rather than regex so each rejection can say exactly what was wrong and where, because bindings are references and never expressions.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Read the root word, which decides the shape: input, nodes.&lt;id&gt;.output, assets.&lt;name&gt;, or item, index, count.
    /// 2. Read the remaining path of names and [n] indexes, up to the depth limit.
    /// 3. Reject anything else with its position, because a binding is a reference, never an expression.
    /// </remarks>
    private static bool TryParseReference(string inner, out BindingReference reference, out string error)
    {
        reference = null!;
        error = string.Empty;

        if (inner.Length == 0)
        {
            error = "the binding is empty.";
            return false;
        }

        var pos = 0;
        var rootWord = ReadWord(inner, ref pos, allowDash: false);

        BindingRoot root;
        string? id = null;
        switch (rootWord)
        {
            case "input": root = BindingRoot.Input; break;
            case "item": root = BindingRoot.Item; break;
            case "index": root = BindingRoot.Index; break;
            case "count": root = BindingRoot.Count; break;
            case "nodes":
                root = BindingRoot.Node;
                if (!ExpectDot(inner, ref pos, out error)) { return false; }
                id = ReadWord(inner, ref pos, allowDash: true);
                if (id.Length == 0) { error = "expected a node id after 'nodes.'."; return false; }
                if (!ExpectDot(inner, ref pos, out error)) { return false; }
                if (ReadWord(inner, ref pos, allowDash: false) != "output") { error = $"expected 'output' after 'nodes.{id}.' (only a node's output can be referenced)."; return false; }
                break;
            case "assets":
                root = BindingRoot.Asset;
                if (!ExpectDot(inner, ref pos, out error)) { return false; }
                id = ReadWord(inner, ref pos, allowDash: true);
                if (id.Length == 0) { error = "expected an asset name after 'assets.'."; return false; }
                break;
            default:
                error = rootWord.Length == 0
                    ? "a binding must start with input, nodes, assets, item, index or count."
                    : $"unknown root '{rootWord}'; a binding must start with input, nodes, assets, item, index or count.";
                return false;
        }

        var steps = new List<PathStep>();
        while (pos < inner.Length)
        {
            if (inner[pos] == '.')
            {
                pos++;
                var name = ReadWord(inner, ref pos, allowDash: false);
                if (name.Length == 0 || char.IsDigit(name[0]))
                {
                    error = $"expected a property name after '.' at position {pos}.";
                    return false;
                }

                steps.Add(new PathStep(name, null));
            }
            else if (inner[pos] == '[')
            {
                var end = inner.IndexOf(']', pos);
                if (end < 0 || !int.TryParse(inner.AsSpan(pos + 1, end - pos - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                {
                    error = $"expected a whole-number index like [0] at position {pos}.";
                    return false;
                }

                steps.Add(new PathStep(null, index));
                pos = end + 1;
            }
            else
            {
                error = $"unexpected character '{inner[pos]}' at position {pos}; only names, '.' and [n] are allowed (bindings are references, not expressions).";
                return false;
            }

            if (steps.Count > MaxPathSteps)
            {
                error = $"the path is deeper than {MaxPathSteps} steps.";
                return false;
            }
        }

        if ((root == BindingRoot.Index || root == BindingRoot.Count) && steps.Count > 0)
        {
            error = $"'{rootWord}' is a single number and has no sub-path.";
            return false;
        }

        reference = new BindingReference(root, id, steps, inner);
        return true;
    }

    /// <summary>Reads a run of name characters from pos, advancing it. Dashes are allowed only where a node id can contain one.</summary>
    private static string ReadWord(string s, ref int pos, bool allowDash)
    {
        var start = pos;
        while (pos < s.Length && (IsWordChar(s[pos]) || (allowDash && s[pos] == '-')))
        {
            pos++;
        }

        return s[start..pos];
    }

    /// <summary>True for the characters a binding name may contain. Deliberately ASCII only, so a lookalike character cannot produce a reference that reads as something else.</summary>
    private static bool IsWordChar(char c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_';

    /// <summary>Consumes the dot that must separate two parts of a reference, reporting its position if it is missing.</summary>
    private static bool ExpectDot(string s, ref int pos, out string error)
    {
        error = string.Empty;
        if (pos < s.Length && s[pos] == '.')
        {
            pos++;
            return true;
        }

        error = $"expected '.' at position {pos}.";
        return false;
    }
}
