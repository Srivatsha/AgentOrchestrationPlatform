// File: ModelVisibleColumnNames.cs
// The one rule for which declared column names may be shown to a model (in a tool description or a refusal). Declared names can be author or
// catalog text, so only plain identifiers are shown; anything else is left out so it cannot carry instructions (prompt injection).

using System.Text.RegularExpressions;

namespace AgentPlatform.RelationalEngine.Domain;

/// <summary>Filters and caps declared column names for text the model sees; shared so descriptions and refusals cannot drift.</summary>
public static class ModelVisibleColumnNames
{
    private static readonly Regex PlainName = new("^[A-Za-z_][A-Za-z0-9_]{0,63}$", RegexOptions.CultureInvariant);

    /// <summary>Tells whether a column name is a plain identifier and so safe to show to a model.</summary>
    /// <param name="name">The declared name (may be null).</param>
    /// <returns>True for letters, digits and underscores only, starting with a letter or underscore, at most 64 characters.</returns>
    public static bool IsPlain(string? name) => name is not null && PlainName.IsMatch(name);

    /// <summary>Builds the comma-separated list of column names to show, or an empty string when none qualify.</summary>
    /// <param name="declared">The declared column names, in order.</param>
    /// <param name="max">The most names to show.</param>
    /// <returns>The plain names joined by ", " (cap applied after filtering), with ", ..." appended when plain names were cut.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Keep only plain identifiers.
    /// 2. Take at most max; add "..." when more plain names exist.
    /// </remarks>
    public static string List(IEnumerable<string?> declared, int max)
    {
        var plain = declared.Where(IsPlain).Select(n => n!).ToList();
        if (plain.Count == 0)
        {
            return string.Empty;
        }

        return string.Join(", ", plain.Take(max)) + (plain.Count > max ? ", ..." : string.Empty);
    }
}
