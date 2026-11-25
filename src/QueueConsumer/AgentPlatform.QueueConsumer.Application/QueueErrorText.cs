// File: QueueErrorText.cs
// Turns what a run recorded about its failure into the message stored on the queue item (build-queue-consumer, threat note QC18). The item's text is read by more people
// than the run's own detail is, so it is built defensively: the shared run-text redaction filter runs first (when supplied), then this class removes what the filter does not
// know about at a queue item's boundary: URL query strings, Windows, UNC and absolute Unix paths, bearer tokens, JWTs, connection-string and key=value secrets, and long
// token-like runs; control characters are dropped; the whole message is capped at 2,000 characters and ends with the run id so the Console can link to the run.
// A false positive costs a little readability; a miss would copy a secret, so the patterns lean to removing.

namespace AgentPlatform.QueueConsumer.Application;

using System.Text;
using System.Text.RegularExpressions;

/// <summary>Builds the redacted, capped error text of a failed queue item.</summary>
public static class QueueErrorText
{
    /// <summary>The longest message stored on an item (including the run id suffix).</summary>
    public const int MaxLength = 2000;

    private const string Withheld = "[withheld]";
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly (Regex Pattern, string Replacement)[] Rules =
    {
        // URL query strings (tokens and signatures travel there).
        (new Regex(@"(https?://[^\s""'?#]+)\?[^\s""'#]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout), "$1?[query withheld]"),
        // Bearer / Basic credentials.
        (new Regex(@"\b(bearer|basic)\s+[A-Za-z0-9._~+/=\-]{6,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout), "$1 " + Withheld),
        // JWTs.
        (new Regex(@"\beyJ[A-Za-z0-9_\-]{5,}\.[A-Za-z0-9_\-]{5,}\.[A-Za-z0-9_\-]*", RegexOptions.CultureInvariant, RegexTimeout), Withheld),
        // key=value secrets and connection-string parts.
        (new Regex(@"\b(password|pwd|passwd|secret|api[_\-]?key|apikey|access[_\-]?key|token|signature|credentials?)\s*[=:]\s*[^;\s""',}]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout), "$1=" + Withheld),
        (new Regex(@"\b(sig|server|data source|user id|uid|initial catalog|database)\s*=\s*[^;\s""',}]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout), "$1=" + Withheld),
        // Windows drive paths and UNC paths.
        (new Regex(@"\b[A-Za-z]:[\\/][^\s""'<>|]*", RegexOptions.CultureInvariant, RegexTimeout), "[path withheld]"),
        (new Regex(@"\\\\[^\s""'<>|]+", RegexOptions.CultureInvariant, RegexTimeout), "[path withheld]"),
        // Absolute Unix paths with at least two segments (so "and/or" and "n/a" survive).
        (new Regex(@"(?<![\w:/.\-])/(?:[\w.\-~]+/)+[\w.\-~]*", RegexOptions.CultureInvariant, RegexTimeout), "[path withheld]"),
        // Long token-like runs (base64, hex, ids that are secrets).
        (new Regex(@"[A-Za-z0-9+/_\-]{40,}={0,2}", RegexOptions.CultureInvariant, RegexTimeout), Withheld),
    };

    /// <summary>Builds the message for a failed run.</summary>
    /// <param name="rawText">What the run recorded (category and detail, an output summary or a cancel reason); may be null or empty.</param>
    /// <param name="runId">The run, appended so the item points at it.</param>
    /// <param name="sharedFilter">The platform's shared run-text redaction filter, applied before the local rules; null in a host without it.</param>
    /// <returns>The sanitized message, at most <see cref="MaxLength"/> characters, ending with the run id.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Take the raw text (or a fixed fallback), run the shared filter, then every local rule. A rule that times out removes the whole text (fail closed).
    /// 2. Drop control characters and collapse whitespace.
    /// 3. Cap so that the text plus " [run &lt;id&gt;]" is at most MaxLength characters.
    /// </remarks>
    public static string Build(string? rawText, Guid runId, Func<string, string>? sharedFilter = null)
    {
        var suffix = $" [run {runId}]";
        var text = string.IsNullOrWhiteSpace(rawText) ? "The run did not record an error." : rawText;

        try
        {
            if (sharedFilter is not null)
            {
                text = sharedFilter(text);
            }

            foreach (var (pattern, replacement) in Rules)
            {
                text = pattern.Replace(text, replacement);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            text = "The run's error text was withheld.";
        }

        var cleaned = new StringBuilder(text.Length);
        var previousSpace = false;
        foreach (var ch in text)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                if (!previousSpace)
                {
                    cleaned.Append(' ');
                }

                previousSpace = true;
                continue;
            }

            previousSpace = false;
            cleaned.Append(ch);
        }

        var body = cleaned.ToString().Trim();
        var room = MaxLength - suffix.Length;
        if (body.Length > room)
        {
            body = body[..(room - 1)] + "…";
        }

        return body + suffix;
    }
}
