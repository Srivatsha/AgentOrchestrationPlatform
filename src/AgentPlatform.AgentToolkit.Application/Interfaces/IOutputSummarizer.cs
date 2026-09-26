// File: IOutputSummarizer.cs
// The output trimming/summarization port this chunk's Deliverables require to run "inside the
// connector, before results reach the Harness's context - do not defer this to the Harness."
// A separate interface (rather than inlining trim logic into every connector) so the same,
// once-tested budget/truncation policy is shared by every connector type, present and future.

using AgentPlatform.AgentToolkit.Application.Dtos;

namespace AgentPlatform.AgentToolkit.Application.Interfaces;

/// <summary>
/// Reduces a connector's raw captured output to a bounded size before it is returned to the
/// caller, so a multi-KB screen dump or API response body is never passed back verbatim.
/// </summary>
public interface IOutputSummarizer
{
    /// <summary>
    /// Trims <paramref name="rawContent"/> to at most <paramref name="maxCharacters"/>
    /// characters, reporting whether truncation actually occurred.
    /// </summary>
    /// <param name="rawContent">The full, untrimmed captured output.</param>
    /// <param name="maxCharacters">The configured output-size budget for the calling connector.</param>
    /// <returns>An <see cref="OutputSummaryResult"/> carrying the (possibly trimmed) content and truncation metadata.</returns>
    OutputSummaryResult Summarize(string rawContent, int maxCharacters);
}
