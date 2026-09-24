// File: component-technical-specification.md §8's IContextCompactor, signature and Steps text
// reproduced verbatim. The one hard guarantee every implementation must uphold, regardless of
// strategy (sliding-window, summarization-based, or something else entirely per the spec's LSP
// clause): a turn flagged AgentTurn.IsPinned is never dropped, however old it is or however far
// over budget the context runs as a result.

using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentHarness.Domain.ValueObjects;

namespace AgentPlatform.AgentHarness.Application.Interfaces;

/// <summary>Reduces accumulated context to fit a token budget without discarding decision-relevant information.</summary>
public interface IContextCompactor
{
    /// <summary>
    /// Produces a reduced copy of <paramref name="context"/> that fits (or comes as close as
    /// possible to fitting, without ever dropping a pinned turn) within <paramref name="budget"/>.
    /// </summary>
    /// <param name="context">The context to compact. Left unmodified — this method never mutates its input.</param>
    /// <param name="budget">The token budget the result should fit within.</param>
    /// <returns>A new <see cref="AgentContext"/> reflecting the compaction pass.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Partition turns into "recent" (kept verbatim, last N turns) and
    ///    "older" (candidates for compaction).
    /// 2. Summarize older turns via a cheap/fast model call — this is
    ///    itself an LLM call routed through the Gateway, so it is also
    ///    subject to the same telemetry and cost accounting.
    /// 3. Replace the older turns with the summary; retain any turn
    ///    flagged as "pinned" (e.g. the original task instructions)
    ///    regardless of age.
    /// </remarks>
    Task<AgentContext> CompactAsync(AgentContext context, TokenBudget budget);
}
