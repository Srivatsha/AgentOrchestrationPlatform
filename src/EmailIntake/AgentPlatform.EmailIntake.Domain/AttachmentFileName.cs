// File: AttachmentFileName.cs
// The display filename of an attachment (control EI-C26). A sender chooses every byte of a filename, so the name is DISPLAY ONLY and never a storage key (artifacts
// are addressed by Guids, ArtifactKey). Rules: path parts stripped (both separators), the EI-C19 character rules, the Windows-reserved characters <>:"|?* replaced,
// trailing dots and spaces removed, Windows reserved device names (CON, PRN, AUX, NUL, COM1-9, LPT1-9, with any extension) prefixed with "_", at most 120 characters
// keeping the extension, and an empty result becomes attachment-<n>.<ext>. The extension helper returns a short lower-case extension for audit and classification.

using System.Text;

namespace AgentPlatform.EmailIntake.Domain;

/// <summary>Sanitises attachment filenames for display.</summary>
public static class AttachmentFileName
{
    /// <summary>The maximum characters of a sanitised name.</summary>
    public const int MaxLength = 120;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Sanitises a filename.</summary>
    /// <param name="raw">The decoded filename (RFC 2231 and encoded-words already decoded by the parser), or null.</param>
    /// <param name="index">The 1-based attachment number for the fallback name.</param>
    /// <param name="fallbackExtension">The extension of the sniffed kind for the fallback name (for example pdf), or null.</param>
    /// <returns>The display name.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Keep only the text after the last / or \ (path parts stripped).
    /// 2. Apply the header rules of MailTextSanitizer (controls, bidi and zero-width removed).
    /// 3. Replace &lt;&gt;:"|?* with underscores; remove trailing dots and spaces.
    /// 4. A reserved device name as the stem (before the first dot) gets a leading underscore.
    /// 5. Longer than 120 characters: cut the stem and keep the extension (when the extension is at most 10 characters).
    /// 6. Empty: attachment-n.ext.
    /// </remarks>
    public static string Sanitize(string? raw, int index, string? fallbackExtension)
    {
        var name = raw ?? string.Empty;
        var slash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
        if (slash >= 0)
        {
            name = name[(slash + 1)..];
        }

        name = MailTextSanitizer.Header(name, 1024);
        var builder = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            builder.Append(c is '<' or '>' or ':' or '"' or '|' or '?' or '*' ? '_' : c);
        }

        name = builder.ToString().TrimEnd('.', ' ').TrimStart(' ');
        if (name.Length > 0)
        {
            var dot = name.IndexOf('.');
            var stem = dot < 0 ? name : name[..dot];
            if (ReservedNames.Contains(stem.TrimEnd(' ')))
            {
                name = "_" + name;
            }
        }

        if (name.Length > MaxLength)
        {
            var extension = ExtensionOf(name);
            var keep = extension.Length is > 0 and <= 10 ? "." + extension : string.Empty;
            var stemLength = MaxLength - keep.Length;
            var stem = name[..stemLength];
            if (char.IsHighSurrogate(stem[^1]))
            {
                stem = stem[..^1];
            }

            name = stem.TrimEnd('.', ' ') + keep;
        }

        if (name.Length == 0 || name.All(c => c == '.'))
        {
            name = "attachment-" + index + (string.IsNullOrEmpty(fallbackExtension) ? string.Empty : "." + fallbackExtension);
        }

        return name;
    }

    /// <summary>The lower-case extension of a name (text after the last dot), at most 10 letters or digits, or empty.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The extension without the dot, or empty when none or when it is not plain letters and digits.</returns>
    public static string ExtensionOf(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return string.Empty;
        }

        var dot = name.LastIndexOf('.');
        if (dot < 0 || dot == name.Length - 1)
        {
            return string.Empty;
        }

        var extension = name[(dot + 1)..].Trim().ToLowerInvariant();
        return extension.Length <= 10 && extension.All(char.IsAsciiLetterOrDigit) ? extension : string.Empty;
    }
}
