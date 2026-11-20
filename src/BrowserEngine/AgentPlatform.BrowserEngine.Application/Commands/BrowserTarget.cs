// File: BrowserTarget.cs
// How an element is named (build-browser-engine; brief deliverable 4 "Targets"): CSS, text, role and accessible name, or test id, optionally inside frames, plus
// the timeout and wait-for-page-load every element operation carries. The catalog's target object allows four kinds; only strictSelector exists here, and image,
// anchor and fuzzy targets are refused TARGET_KIND_NOT_SUPPORTED at save and run (BE-C50). The selector string is parsed by OUR grammar, never handed to Playwright
// as is, so no Playwright selector engine (xpath, js, internal:) can be reached:
//     [frame=<css> >> ]* [css=<css> | text=<text> | role=<role>[name="<name>"] | testid=<id>]      (no prefix means css)
// Pure parsing and bounds; no browser.

using System.Text.RegularExpressions;

namespace AgentPlatform.BrowserEngine.Application.Commands;

/// <summary>The kind of selector.</summary>
public enum TargetKind
{
    /// <summary>A CSS selector.</summary>
    Css = 0,

    /// <summary>An element whose text contains the value.</summary>
    Text = 1,

    /// <summary>An accessible role with an optional accessible name.</summary>
    Role = 2,

    /// <summary>A test id (the data-testid attribute).</summary>
    TestId = 3,
}

/// <summary>A parsed element target.</summary>
/// <param name="FrameChain">CSS selectors of the iframes to enter, outermost first; empty for the main frame.</param>
/// <param name="Kind">The selector kind.</param>
/// <param name="Value">The CSS, the text, the role name or the test id.</param>
/// <param name="RoleName">The accessible name for a role target, or null.</param>
public sealed record BrowserTarget(IReadOnlyList<string> FrameChain, TargetKind Kind, string Value, string? RoleName);

/// <summary>Parses the strictSelector grammar.</summary>
public static class BrowserTargetParser
{
    private const int MaxLength = 500;
    private const int MaxFrames = 4;

    private static readonly HashSet<string> Roles = new(StringComparer.Ordinal)
    {
        "alert", "alertdialog", "application", "article", "banner", "blockquote", "button", "caption", "cell", "checkbox", "code", "columnheader", "combobox", "complementary",
        "contentinfo", "definition", "deletion", "dialog", "directory", "document", "emphasis", "feed", "figure", "form", "generic", "grid", "gridcell", "group", "heading", "img",
        "insertion", "link", "list", "listbox", "listitem", "log", "main", "marquee", "math", "meter", "menu", "menubar", "menuitem", "menuitemcheckbox", "menuitemradio",
        "navigation", "none", "note", "option", "paragraph", "presentation", "progressbar", "radio", "radiogroup", "region", "row", "rowgroup", "rowheader", "scrollbar", "search",
        "searchbox", "separator", "slider", "spinbutton", "status", "strong", "subscript", "superscript", "switch", "tab", "table", "tablist", "tabpanel", "term", "textbox", "time",
        "timer", "toolbar", "tooltip", "tree", "treegrid", "treeitem",
    };

    private static readonly Regex RolePattern = new("^(?<role>[a-z]+)(\\[name=\"(?<name>[^\"\\r\\n]{1,200})\"\\])?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly string[] ForbiddenCss = { "javascript:", "<", ">>", "internal:", "xpath=", "js=" };

    /// <summary>Parses a selector string.</summary>
    /// <param name="selector">The strictSelector text.</param>
    /// <param name="target">The parsed target when the grammar accepts it.</param>
    /// <returns>True when the selector is acceptable; false means the caller refuses invalid_arguments.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bound the length and refuse control characters.
    /// 2. Split on " >> " into at most 4 frame prefixes plus one element selector; every frame part must start with frame= and hold a CSS selector.
    /// 3. The element part is css=, text=, role=name or testid=; no prefix means CSS; any other engine prefix (xpath=, js=, internal:, id= ...) is refused.
    /// 4. A role must be a known ARIA role and an optional name is bounded.
    /// </remarks>
    public static bool TryParse(string? selector, out BrowserTarget target)
    {
        target = null!;
        if (string.IsNullOrWhiteSpace(selector) || selector.Length > MaxLength || selector.Any(char.IsControl))
        {
            return false;
        }

        var parts = selector.Split(" >> ", StringSplitOptions.None);
        if (parts.Length > MaxFrames + 1)
        {
            return false;
        }

        var frames = new List<string>();
        for (var i = 0; i < parts.Length - 1; i++)
        {
            var part = parts[i].Trim();
            if (!part.StartsWith("frame=", StringComparison.Ordinal))
            {
                return false;
            }

            var css = part["frame=".Length..].Trim();
            if (!IsPlainCss(css))
            {
                return false;
            }

            frames.Add(css);
        }

        var element = parts[^1].Trim();
        if (element.StartsWith("frame=", StringComparison.Ordinal))
        {
            return false;
        }

        if (element.StartsWith("text=", StringComparison.Ordinal))
        {
            var text = element["text=".Length..];
            if (string.IsNullOrWhiteSpace(text) || text.Length > 200)
            {
                return false;
            }

            target = new BrowserTarget(frames, TargetKind.Text, text, null);
            return true;
        }

        if (element.StartsWith("testid=", StringComparison.Ordinal))
        {
            var id = element["testid=".Length..].Trim();
            if (id.Length is < 1 or > 200 || id.Any(c => char.IsWhiteSpace(c) || c == '"' || c == '\\'))
            {
                return false;
            }

            target = new BrowserTarget(frames, TargetKind.TestId, id, null);
            return true;
        }

        if (element.StartsWith("role=", StringComparison.Ordinal))
        {
            var match = RolePattern.Match(element["role=".Length..].Trim());
            if (!match.Success || !Roles.Contains(match.Groups["role"].Value))
            {
                return false;
            }

            target = new BrowserTarget(frames, TargetKind.Role, match.Groups["role"].Value, match.Groups["name"].Success ? match.Groups["name"].Value : null);
            return true;
        }

        var cssText = element.StartsWith("css=", StringComparison.Ordinal) ? element["css=".Length..].Trim() : element;
        if (!IsPlainCss(cssText))
        {
            return false;
        }

        target = new BrowserTarget(frames, TargetKind.Css, cssText, null);
        return true;
    }

    /// <summary>Tells whether a text is a CSS selector with no engine prefix and none of the forbidden constructs.</summary>
    private static bool IsPlainCss(string css)
    {
        if (string.IsNullOrWhiteSpace(css) || css.Length > MaxLength)
        {
            return false;
        }

        var lower = css.ToLowerInvariant();
        if (ForbiddenCss.Any(f => lower.Contains(f, StringComparison.Ordinal)))
        {
            return false;
        }

        // Another selector engine prefix (xpath=, id=, data-testid= are not CSS): an equals sign before any bracket means an engine prefix.
        var equals = css.IndexOf('=');
        var bracket = css.IndexOf('[');
        if (equals >= 0 && (bracket < 0 || equals < bracket) && char.IsLetter(css[0]))
        {
            return false;
        }

        return !(css.StartsWith("//", StringComparison.Ordinal) || css.StartsWith("..", StringComparison.Ordinal));
    }
}
