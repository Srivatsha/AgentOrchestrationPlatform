// File: DefaultOutputSummarizer.cs
// The one shared trimming policy every connector uses to satisfy this chunk's "output
// trimming/summarization happens inside the connector, before the result reaches the Harness's
// context" requirement. Lives in Application (not Infrastructure) because it is pure,
// synchronous string logic with no I/O or external SDK dependency - exactly the kind of
// use-case-orchestration-adjacent logic the Project structure convention's Services/ folder is
// for, and it needs to be referenced by every connector implementation regardless of which
// external technology that connector's own Infrastructure code talks to.

using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;

namespace AgentPlatform.AgentToolkit.Application.Services;

/// <summary>
/// Truncates raw connector output to a fixed character budget, appending a clear, machine- and
/// human-readable marker when truncation occurs so a downstream reader (the Harness's context,
/// a human reviewing a run) never mistakes trimmed output for the complete response.
/// </summary>
public sealed class DefaultOutputSummarizer : IOutputSummarizer
{
    /// <summary>The marker appended after truncated content, naming how many characters were cut.</summary>
    private const string TruncationMarkerFormat = "\n...[truncated {0} of {1} characters]";

    /// <summary>
    /// Trims <paramref name="rawContent"/> to at most <paramref name="maxCharacters"/> characters.
    /// </summary>
    /// <param name="rawContent">The full, untrimmed captured output. Must not be null.</param>
    /// <param name="maxCharacters">The configured output-size budget; must be positive.</param>
    /// <returns>An <see cref="OutputSummaryResult"/> with the (possibly trimmed) content.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="rawContent"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="maxCharacters"/> is not positive.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Validate inputs — a null raw content or a non-positive budget is a caller bug, not a
    ///    runtime condition to silently tolerate.
    /// 2. If the content already fits within budget, return it unchanged with
    ///    <c>WasTruncated = false</c> — the common case for small API responses.
    /// 3. Otherwise, reserve room for the truncation marker itself (computed against the actual
    ///    original length so the marker's own text never pushes the total back over budget),
    ///    cut the content to what remains, and append the marker naming exactly how many
    ///    characters were removed — never a vague "output was too long."
    /// </remarks>
    public OutputSummaryResult Summarize(string rawContent, int maxCharacters)
    {
        ArgumentNullException.ThrowIfNull(rawContent);
        if (maxCharacters <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCharacters), maxCharacters, "maxCharacters must be positive.");
        }

        var originalLength = rawContent.Length;
        if (originalLength <= maxCharacters)
        {
            return new OutputSummaryResult(rawContent, WasTruncated: false, OriginalLength: originalLength);
        }

        // The marker's own length depends on the two numbers it reports, so compute it once
        // against the worst-case (untruncated) counts and trim the kept-content window to leave
        // room for it exactly, rather than approximating and risking a still-over-budget result.
        var provisionalMarker = string.Format(TruncationMarkerFormat, originalLength, originalLength);
        var keepLength = Math.Max(0, maxCharacters - provisionalMarker.Length);
        var kept = rawContent[..keepLength];
        var actualTruncatedCount = originalLength - keepLength;
        var marker = string.Format(TruncationMarkerFormat, actualTruncatedCount, originalLength);

        return new OutputSummaryResult(kept + marker, WasTruncated: true, OriginalLength: originalLength);
    }
}
