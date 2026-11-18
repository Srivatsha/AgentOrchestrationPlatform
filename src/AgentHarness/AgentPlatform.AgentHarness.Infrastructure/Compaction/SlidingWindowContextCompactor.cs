// File: the one IContextCompactor implementation this chunk ships - a sliding-window strategy
// that keeps the most recent N unpinned turns verbatim, summarizes everything older via a
// cheap/fast ILlmClient call (per component-technical-specification.md §8's own Steps), and -
// the one guarantee that is never negotiable regardless of strategy - never drops a turn flagged
// AgentTurn.IsPinned, however old it is or however far over budget the result still runs.

using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentHarness.Application.Options;
using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentHarness.Domain.Enums;
using AgentPlatform.AgentHarness.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.AgentHarness.Infrastructure.Compaction;

/// <summary>
/// Compacts a context by summarizing all but the most recent unpinned turns via a cheap model
/// call, while always retaining every pinned turn regardless of age.
/// </summary>
public sealed class SlidingWindowContextCompactor : IContextCompactor
{
    /// <summary>The port used for the summarization call — itself routed through the Gateway, per §8.</summary>
    private readonly ILlmClient _llmClient;

    /// <summary>Supplies <see cref="AgentHarnessOptions.RecentTurnsToKeepVerbatim"/> and the summarization complexity hint.</summary>
    private readonly AgentHarnessOptions _options;

    /// <summary>Diagnostics for compaction decisions.</summary>
    private readonly ILogger<SlidingWindowContextCompactor> _logger;

    /// <summary>
    /// Creates the compactor.
    /// </summary>
    /// <param name="llmClient">The port used for the summarization call — itself routed through the Gateway, per §8.</param>
    /// <param name="options">Supplies <see cref="AgentHarnessOptions.RecentTurnsToKeepVerbatim"/> and the summarization complexity hint.</param>
    /// <param name="logger">Diagnostics for compaction decisions.</param>
    public SlidingWindowContextCompactor(ILlmClient llmClient, IOptions<AgentHarnessOptions> options, ILogger<SlidingWindowContextCompactor> logger)
    {
        _llmClient = llmClient;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Produces a reduced copy of <paramref name="context"/>, retaining every pinned turn
    /// unconditionally and the most recent <see cref="AgentHarnessOptions.RecentTurnsToKeepVerbatim"/>
    /// unpinned turns verbatim, with everything else collapsed into a single summary turn.
    /// </summary>
    /// <param name="context">The context to compact. Left unmodified.</param>
    /// <param name="budget">
    /// The token budget the result should fit within. Note: a pinned turn is retained even if it
    /// alone would exceed this budget — see this method's remarks for why correctness beats
    /// blind budget adherence here.
    /// </param>
    /// <returns>A new, compacted <see cref="AgentContext"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Partition the unpinned turns into "older" (candidates for compaction) and "recent"
    ///    (the last RecentTurnsToKeepVerbatim of them, kept verbatim). Pinned turns are excluded
    ///    from this partitioning entirely — they are never candidates for compaction.
    /// 2. If there are no older turns to compact (the whole unpinned transcript already fits the
    ///    recent window), return the context unchanged — compaction that changes nothing has
    ///    nothing to summarize and would only waste a model call.
    /// 3. Otherwise, summarize the older turns via a single cheap/fast ILlmClient call (tagged
    ///    with the configured "compaction" complexity hint so IModelRoutingPolicy can route it
    ///    to a cheaper model than the turn sequence's own reasoning calls).
    /// 4. Rebuild the transcript preserving original relative order: walk the original turns in
    ///    order, keep every pinned turn where it was, keep every recent unpinned turn where it
    ///    was, and replace the run of older turns with exactly one synthetic System-role summary
    ///    turn inserted at the position of the first older turn it replaces. This keeps the
    ///    result chronologically sensible instead of grouping all pinned turns artificially at
    ///    the front regardless of where they actually occurred.
    /// </remarks>
    public async Task<AgentContext> CompactAsync(AgentContext context, TokenBudget budget)
    {
        var unpinned = context.GetUnpinnedTurns();
        var recentCount = Math.Min(_options.RecentTurnsToKeepVerbatim, unpinned.Count);
        var older = unpinned.Take(unpinned.Count - recentCount).ToList();

        if (older.Count == 0)
        {
            _logger.LogInformation(
                "Context for run {RunId} node {NodeId} has nothing old enough to compact; leaving it unchanged.",
                context.RunId, context.NodeId);
            return context;
        }

        var recentIds = new HashSet<Guid>(unpinned.Skip(unpinned.Count - recentCount).Select(t => t.TurnId));
        var olderIds = new HashSet<Guid>(older.Select(t => t.TurnId));

        var summaryText = await SummarizeAsync(context, older).ConfigureAwait(false);
        var summaryTurn = AgentTurn.Create(
            AgentTurnRole.System,
            $"[Compacted summary of {older.Count} earlier turn(s)]: {summaryText}");

        var rebuilt = new List<AgentTurn>(context.Turns.Count);
        var summaryInserted = false;

        foreach (var turn in context.Turns)
        {
            if (turn.IsPinned)
            {
                rebuilt.Add(turn);
                continue;
            }

            if (olderIds.Contains(turn.TurnId))
            {
                if (!summaryInserted)
                {
                    rebuilt.Add(summaryTurn);
                    summaryInserted = true;
                }

                continue; // Drop the original older turn — its content now lives only in the summary.
            }

            if (recentIds.Contains(turn.TurnId))
            {
                rebuilt.Add(turn);
            }
        }

        var compacted = context.WithReplacedTurns(rebuilt);

        if (!budget.Fits(compacted.EstimatedTokenCount))
        {
            // Pinned turns (and the summary/recent window) still don't fit. Correctness beats
            // blind budget adherence here: a pinned turn is never dropped to force a fit, so this
            // is logged as a real, actionable warning rather than silently swallowed.
            _logger.LogWarning(
                "Context for run {RunId} node {NodeId} still exceeds its token budget ({Tokens} tokens) after compaction, because retaining every pinned turn takes priority over fitting the budget.",
                context.RunId, context.NodeId, compacted.EstimatedTokenCount);
        }

        return compacted;
    }

    /// <summary>
    /// Summarizes a run of older turns via a single, cheap/fast LLM call.
    /// </summary>
    /// <param name="context">The owning context, for RunId/NodeId/TenantId tagging.</param>
    /// <param name="olderTurns">The turns to summarize.</param>
    /// <returns>The model's summary text, or an empty string if it returned none.</returns>
    private async Task<string> SummarizeAsync(AgentContext context, IReadOnlyList<AgentTurn> olderTurns)
    {
        var transcript = string.Join("\n", olderTurns.Select(RenderForSummarization));

        var request = new LlmRequest(
            context.RunId,
            context.NodeId,
            context.TenantId,
            $"Summarize the following turns concisely, preserving any facts or decisions needed later:\n{transcript}",
            Array.Empty<string>(),
            new Dictionary<string, string> { ["complexity"] = _options.CompactionComplexityHint });

        // IContextCompactor.CompactAsync's signature is fixed by component-technical-specification.md
        // §8 with no CancellationToken parameter; CancellationToken.None is used for this
        // internal summarization call as a documented consequence of that fixed contract, not an
        // oversight.
        var response = await _llmClient.CompleteAsync(request, CancellationToken.None).ConfigureAwait(false);
        return response.AssistantText ?? string.Empty;
    }

    private static string RenderForSummarization(AgentTurn turn) => $"{turn.Role}: {turn.TextContent}";
}
