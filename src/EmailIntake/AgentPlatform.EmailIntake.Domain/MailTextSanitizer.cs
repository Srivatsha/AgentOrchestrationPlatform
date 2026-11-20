// File: MailTextSanitizer.cs
// Header and body text sanitising for email intake (control EI-C19). Every string that leaves the MIME parser for a database row, a queue item payload or the Console
// passes through here: NFC normalisation; C0 and C1 control characters removed (a body keeps LF and TAB; a header value keeps neither, so a CR/LF can never split a
// header or a log line); bidi overrides and isolates (U+202A-U+202E, U+2066-U+2069) and zero-width characters (U+200B-U+200D, U+2060, U+FEFF) removed, so a
// filename or subject cannot display differently from what it is; then cut to a length cap. The decoded text is DATA: nothing here interprets it.

using System.Text;

namespace AgentPlatform.EmailIntake.Domain;

/// <summary>Sanitises text taken from an untrusted message.</summary>
public static class MailTextSanitizer
{
    /// <summary>Sanitises a header value (subject, display name): every control character removed (CR and LF included), then cut.</summary>
    /// <param name="value">The decoded value, or null.</param>
    /// <param name="maxChars">The maximum characters kept.</param>
    /// <returns>The sanitised value (empty for null).</returns>
    public static string Header(string? value, int maxChars) => Clean(value, keepLineBreaks: false, maxChars, out _);

    /// <summary>Sanitises body text: LF and TAB kept (CR LF folded to LF), every other control removed, then cut to the body cap.</summary>
    /// <param name="value">The decoded text, or null.</param>
    /// <param name="truncated">True when the text was longer than the cap.</param>
    /// <returns>The sanitised text.</returns>
    public static string Body(string? value, out bool truncated) => Clean(value, keepLineBreaks: true, IntakeLimits.MaxBodyChars, out truncated);

    /// <summary>True for a character that is removed from every value (bidi controls and zero-width characters).</summary>
    /// <param name="c">The character.</param>
    /// <returns>True when the character is never kept.</returns>
    public static bool IsInvisibleOrBidi(char c) =>
        c is >= '‪' and <= '‮' or >= '⁦' and <= '⁩' or >= '​' and <= '‍' or '⁠' or '﻿' or '‎' or '‏' or '؜';

    /// <summary>The shared cleaning walk.</summary>
    /// <param name="value">The input.</param>
    /// <param name="keepLineBreaks">True to keep LF and TAB.</param>
    /// <param name="maxChars">The cap.</param>
    /// <param name="truncated">True when the result was cut.</param>
    /// <returns>The cleaned text.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Null or empty is empty. Lone surrogates are replaced with U+FFFD so normalisation never throws.
    /// 2. Normalise to NFC.
    /// 3. Walk: CR LF becomes LF (body) or a space (header); every C0/C1 control except LF and TAB in a body is dropped; bidi and zero-width characters are dropped.
    /// 4. Cut at the cap without splitting a surrogate pair.
    /// </remarks>
    private static string Clean(string? value, bool keepLineBreaks, int maxChars, out bool truncated)
    {
        truncated = false;
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var repaired = RepairSurrogates(value);
        string normalized;
        try
        {
            normalized = repaired.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            normalized = repaired;
        }

        var builder = new StringBuilder(Math.Min(normalized.Length, maxChars + 1));
        for (var i = 0; i < normalized.Length; i++)
        {
            var c = normalized[i];
            if (c == '\r')
            {
                if (i + 1 < normalized.Length && normalized[i + 1] == '\n')
                {
                    continue;
                }

                c = '\n';
            }

            if (c == '\n' || c == '\t')
            {
                builder.Append(keepLineBreaks ? c : ' ');
            }
            else if (char.IsControl(c) || IsInvisibleOrBidi(c))
            {
                continue;
            }
            else
            {
                builder.Append(c);
            }

            if (builder.Length > maxChars)
            {
                break;
            }
        }

        if (builder.Length > maxChars)
        {
            truncated = true;
            var cut = maxChars;
            if (cut > 0 && char.IsHighSurrogate(builder[cut - 1]))
            {
                cut--;
            }

            builder.Length = cut;
        }

        return keepLineBreaks ? builder.ToString() : builder.ToString().Trim();
    }

    /// <summary>Replaces lone surrogates with U+FFFD.</summary>
    /// <param name="value">The input.</param>
    /// <returns>The repaired text.</returns>
    private static string RepairSurrogates(string value)
    {
        StringBuilder? builder = null;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var lone = (char.IsHighSurrogate(c) && (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1])))
                || (char.IsLowSurrogate(c) && (i == 0 || !char.IsHighSurrogate(value[i - 1])));
            if (lone)
            {
                builder ??= new StringBuilder(value, 0, i, value.Length);
                builder.Append('�');
            }
            else
            {
                builder?.Append(c);
            }
        }

        return builder?.ToString() ?? value;
    }
}
