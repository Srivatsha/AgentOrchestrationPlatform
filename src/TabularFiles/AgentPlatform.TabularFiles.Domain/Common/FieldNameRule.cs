// File: FieldNameRule.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: turns header texts into binding-safe field names (brief D1/D2). Binding names are [A-Za-z_][A-Za-z0-9_]*, so `{{item.Invoice Number}}` cannot
// parse; the field `Invoice_Number` can. Pure, linear, no regular expressions.
using System.Globalization;
using System.Text;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>Builds the field names of a table from its header texts.</summary>
public static class FieldNameRule
{
    /// <summary>The reserved field that carries the source row number.</summary>
    public const string ReservedRowField = "_row";

    /// <summary>
    /// Maps every header to a unique, binding-safe field name.
    /// Steps: 1) trim the header; 2) every run of characters outside [A-Za-z0-9_] becomes one underscore; 3) trim leading and trailing underscores;
    /// 4) a leading digit gets an underscore prefix; 5) an empty result becomes column{N}; 6) cut to 64 characters; 7) a clash (case-insensitive, with
    /// earlier columns and with the reserved `_row`) gets _2, _3, ... in column order, the base cut so the whole name stays within 64 characters.
    /// </summary>
    /// <param name="headers">The header texts in column order (null or empty entries allowed).</param>
    /// <returns>One field name per header, in the same order.</returns>
    public static string[] Build(IReadOnlyList<string?> headers)
    {
        var result = new string[headers.Count];
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ReservedRowField };
        for (int i = 0; i < headers.Count; i++)
        {
            string baseName = Sanitize(headers[i], i + 1);
            string name = baseName;
            int n = 2;
            while (!used.Add(name))
            {
                string suffix = "_" + n.ToString(CultureInfo.InvariantCulture);
                int keep = Math.Min(baseName.Length, TableReadLimits.MaxFieldNameLength - suffix.Length);
                name = baseName.Substring(0, keep) + suffix;
                n++;
            }
            result[i] = name;
        }
        return result;
    }

    /// <summary>
    /// The single-header part of the rule (steps 1 to 6 above).
    /// </summary>
    /// <param name="header">The header text.</param>
    /// <param name="columnNumber">The 1-based column number used for the column{N} fallback.</param>
    /// <returns>The sanitised name before clash handling.</returns>
    public static string Sanitize(string? header, int columnNumber)
    {
        string text = (header ?? string.Empty).Trim();
        var sb = new StringBuilder(Math.Min(text.Length, 128));
        bool inRun = false;
        foreach (char c in text)
        {
            bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_';
            if (ok) { sb.Append(c); inRun = false; }
            else if (!inRun) { sb.Append('_'); inRun = true; }
            if (sb.Length > 4096) break;
        }
        string s = sb.ToString().Trim('_');
        if (s.Length > 0 && s[0] >= '0' && s[0] <= '9') s = "_" + s;
        if (s.Length == 0) s = "column" + columnNumber.ToString(CultureInfo.InvariantCulture);
        if (s.Length > TableReadLimits.MaxFieldNameLength) s = s.Substring(0, TableReadLimits.MaxFieldNameLength);
        return s;
    }
}
