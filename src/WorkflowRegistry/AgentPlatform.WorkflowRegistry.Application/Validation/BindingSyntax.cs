// File: BindingSyntax.cs
// A small reader for the binding syntax authors put in node properties ({{input.x}}, {{nodes.id.output.a.b[0]}}, {{assets.Name}}, {{item.x}}, {{index}},
// {{count}}), used by the promotion checks for the agent contracts (ADR 0002): finding which upstream node and which path a mapping value points at, so its type can
// be checked against a schema. The Registry cannot reference the Agent Runner (see ArtifactBindingRule), so this mirrors the Runner's BindingTemplate grammar
// for READING references only; the Runner stays the one place that resolves them. A binding is a reference, never an expression: names, '.', and [n] only.
// Grammar: a template is literals and "{{" reference "}}"; "\{{" is a literal "{{". reference := input path | item path | index | count |
// nodes.ID.output path | assets.NAME path; path := (.name | [digits])*; name := [A-Za-z_][A-Za-z0-9_]*; ID := [A-Za-z0-9_-]+.

using System.Globalization;

namespace AgentPlatform.WorkflowRegistry.Application.Validation;

/// <summary>What a binding reference is rooted at.</summary>
internal enum BindingRootKind
{
    /// <summary>The run's input payload.</summary>
    Input,

    /// <summary>An earlier node's output.</summary>
    Node,

    /// <summary>A named asset.</summary>
    Asset,

    /// <summary>The current for-each element.</summary>
    Item,

    /// <summary>The for-each index.</summary>
    Index,

    /// <summary>The for-each count.</summary>
    Count,
}

/// <summary>One step of a path: a property name or an array index.</summary>
/// <param name="Name">The property name, or null for an index step.</param>
/// <param name="Index">The array index, or null for a name step.</param>
internal readonly record struct BindingStep(string? Name, int? Index);

/// <summary>A parsed reference.</summary>
/// <param name="Root">What it is rooted at.</param>
/// <param name="Id">The node id or asset name; null otherwise.</param>
/// <param name="Steps">The path below the root.</param>
/// <param name="Text">The reference text without braces.</param>
internal sealed record BindingRef(BindingRootKind Root, string? Id, IReadOnlyList<BindingStep> Steps, string Text);

/// <summary>Reads binding templates for the promotion checks.</summary>
internal static class BindingSyntax
{
    /// <summary>Longest text read, matching the Runner's template cap.</summary>
    private const int MaxLength = 16_384;

    /// <summary>Most references read from one text, matching the Runner's cap.</summary>
    private const int MaxReferences = 64;

    /// <summary>Reads a text into its references and whether the whole text is exactly one reference.</summary>
    /// <param name="text">The text.</param>
    /// <param name="references">The references in order.</param>
    /// <param name="isSingleReference">True when the text is one reference with nothing around it (the case that keeps a JSON value's type).</param>
    /// <param name="error">Why the text is not a well-formed template.</param>
    /// <returns>True when the text is well formed (a text with no braces is well formed with no references).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Walk the text; "\{{" is a literal; "{{" opens a reference that must close with "}}".
    /// 2. Parse each inner text against the grammar in the file header.
    /// </remarks>
    public static bool TryRead(string text, out IReadOnlyList<BindingRef> references, out bool isSingleReference, out string error)
    {
        var found = new List<BindingRef>();
        references = found;
        isSingleReference = false;
        error = string.Empty;
        if (text.Length > MaxLength)
        {
            error = $"The value is longer than {MaxLength} characters.";
            return false;
        }

        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '\\' && i + 2 < text.Length && text[i + 1] == '{' && text[i + 2] == '{')
            {
                i += 3;
                continue;
            }

            if (text[i] == '{' && i + 1 < text.Length && text[i + 1] == '{')
            {
                var close = text.IndexOf("}}", i + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    error = "A binding is not closed: it must end with closing braces.";
                    return false;
                }

                if (found.Count >= MaxReferences)
                {
                    error = $"A value may hold at most {MaxReferences} bindings.";
                    return false;
                }

                var inner = text.Substring(i + 2, close - i - 2).Trim();
                if (!TryParseReference(inner, out var reference, out var referenceError))
                {
                    error = $"Invalid binding '{Cap(inner)}': {referenceError}";
                    return false;
                }

                found.Add(reference);
                i = close + 2;
                continue;
            }

            i++;
        }

        // A single reference may be surrounded by whitespace only (the Runner trims before testing).
        isSingleReference = found.Count == 1 && text.Trim().StartsWith("{{", StringComparison.Ordinal) && text.Trim().EndsWith("}}", StringComparison.Ordinal)
            && text.Trim().IndexOf("{{", 2, StringComparison.Ordinal) < 0;
        return true;
    }

    /// <summary>Parses the text between braces into a reference.</summary>
    private static bool TryParseReference(string inner, out BindingRef reference, out string error)
    {
        reference = null!;
        error = string.Empty;
        var pos = 0;
        var rootWord = ReadWord(inner, ref pos, allowDash: false);
        BindingRootKind root;
        string? id = null;
        switch (rootWord)
        {
            case "input": root = BindingRootKind.Input; break;
            case "item": root = BindingRootKind.Item; break;
            case "index": root = BindingRootKind.Index; break;
            case "count": root = BindingRootKind.Count; break;
            case "nodes":
                root = BindingRootKind.Node;
                if (!Dot(inner, ref pos))
                {
                    error = "expected '.' after 'nodes'.";
                    return false;
                }

                id = ReadWord(inner, ref pos, allowDash: true);
                if (id.Length == 0 || !Dot(inner, ref pos) || ReadWord(inner, ref pos, allowDash: false) != "output")
                {
                    error = "expected nodes.<id>.output.";
                    return false;
                }

                break;
            case "assets":
                root = BindingRootKind.Asset;
                if (!Dot(inner, ref pos) || (id = ReadWord(inner, ref pos, allowDash: true)).Length == 0)
                {
                    error = "expected an asset name after 'assets.'.";
                    return false;
                }

                break;
            default:
                error = "a binding must start with input, nodes, assets, item, index or count.";
                return false;
        }

        var steps = new List<BindingStep>();
        while (pos < inner.Length)
        {
            if (inner[pos] == '.')
            {
                pos++;
                var name = ReadWord(inner, ref pos, allowDash: false);
                if (name.Length == 0 || char.IsDigit(name[0]))
                {
                    error = "expected a property name after '.'.";
                    return false;
                }

                steps.Add(new BindingStep(name, null));
            }
            else if (inner[pos] == '[')
            {
                var end = inner.IndexOf(']', pos);
                if (end < 0 || !int.TryParse(inner.AsSpan(pos + 1, end - pos - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                {
                    error = "expected a whole-number index like [0].";
                    return false;
                }

                steps.Add(new BindingStep(null, index));
                pos = end + 1;
            }
            else
            {
                error = "only names, '.' and [n] are allowed (a binding is a reference, not an expression).";
                return false;
            }

            if (steps.Count > 16)
            {
                error = "the path is deeper than 16 steps.";
                return false;
            }
        }

        if ((root == BindingRootKind.Index || root == BindingRootKind.Count) && steps.Count > 0)
        {
            error = $"'{rootWord}' is a single number and has no sub-path.";
            return false;
        }

        reference = new BindingRef(root, id, steps, inner);
        return true;
    }

    /// <summary>Reads a run of name characters.</summary>
    private static string ReadWord(string s, ref int pos, bool allowDash)
    {
        var start = pos;
        while (pos < s.Length && (s[pos] is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' || (allowDash && s[pos] == '-')))
        {
            pos++;
        }

        return s[start..pos];
    }

    /// <summary>Consumes a dot.</summary>
    private static bool Dot(string s, ref int pos)
    {
        if (pos < s.Length && s[pos] == '.')
        {
            pos++;
            return true;
        }

        return false;
    }

    /// <summary>Cuts text for a message.</summary>
    private static string Cap(string text) => text.Length <= 60 ? text : text[..60] + "...";
}
