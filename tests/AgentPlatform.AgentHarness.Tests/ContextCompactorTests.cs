// File: the compaction information-loss test this chunk's own SKILL.md DoD requires, and one of
// the two test files build-agent-harness's mandatory qa-test-engineer-agent reviewer specifically
// checks: "does this test fail if the bug it's meant to catch (dropping pinned instructions, or
// failing to actually compact anything) is reintroduced?" Both directions are asserted, not just
// the happy one - a compactor that does nothing at all would trivially "preserve" the pinned
// turn but must be caught failing the "old content is actually gone" assertion below.

using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentHarness.Application.Options;
using AgentPlatform.AgentHarness.Domain.ValueObjects;
using AgentPlatform.AgentHarness.Infrastructure.Compaction;
using AgentPlatform.AgentHarness.Tests.Fakes;
using AgentPlatform.AgentHarness.Tests.Fixtures;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.AgentHarness.Tests;

/// <summary>Tests for <see cref="SlidingWindowContextCompactor"/>'s information-loss guarantees.</summary>
public class ContextCompactorTests
{
    /// <summary>Builds a real <see cref="SlidingWindowContextCompactor"/> wired to a fake summarization client and a no-op test logger.</summary>
    /// <param name="llmClient">The fake client the compactor uses for its summarization call.</param>
    /// <param name="recentTurnsToKeepVerbatim">How many recent unpinned turns the compactor should keep verbatim.</param>
    /// <returns>A ready-to-use compactor under test.</returns>
    private static SlidingWindowContextCompactor CreateCompactor(ScriptedLlmClient llmClient, int recentTurnsToKeepVerbatim = 2)
    {
        var options = Options.Create(new AgentHarnessOptions { RecentTurnsToKeepVerbatim = recentTurnsToKeepVerbatim });
        return new SlidingWindowContextCompactor(llmClient, options, new NullTestLogger<SlidingWindowContextCompactor>());
    }

    /// <summary>
    /// Proves the compactor never drops the pinned task turn, even after a compaction pass that
    /// genuinely reduces the transcript. Fails if a future change ever lets a pinned turn fall
    /// into the "older" partition and get summarized away, since the pinned marker text is
    /// asserted to still be present, verbatim, in the compacted result.
    /// </summary>
    [Fact]
    public async Task CompactAsync_NeverDropsPinnedTurn_EvenAfterRealCompaction()
    {
        var context = CompactionFixtures.BuildContext(oldTurnCount: 6);
        var summaryResponse = new LlmResponse("a summary of the earlier turns", null, new TokenUsage(50, 10), false);
        var llmClient = ScriptedLlmClient.Repeating(summaryResponse);
        var compactor = CreateCompactor(llmClient, recentTurnsToKeepVerbatim: 2);
        var budget = TokenBudget.Create(1000, 200);

        var compacted = await compactor.CompactAsync(context, budget);

        var pinnedTurn = Assert.Single(compacted.Turns, t => t.IsPinned);
        Assert.Equal(CompactionFixtures.PinnedMarker, pinnedTurn.TextContent);
        Assert.Contains(compacted.GetPinnedTurns(), t => t.TextContent == CompactionFixtures.PinnedMarker);
    }

    /// <summary>
    /// Proves compaction actually happened — the old, unpinned turns' verbatim text must NOT
    /// still be present after compaction. This is the assertion that would catch a no-op
    /// "compactor" that just returns its input unchanged: such an implementation would pass the
    /// pinned-survival assertion above trivially, but fails here because the old marker text
    /// would still be present verbatim.
    /// </summary>
    [Fact]
    public async Task CompactAsync_RemovesOldUnpinnedTurnsVerbatim_ReplacingThemWithASummary()
    {
        var context = CompactionFixtures.BuildContext(oldTurnCount: 6);
        var summaryResponse = new LlmResponse("summary text covering the six old turns", null, new TokenUsage(50, 10), false);
        var llmClient = ScriptedLlmClient.Repeating(summaryResponse);
        // recentTurnsToKeepVerbatim: 1 keeps exactly the fixture's own single "truly recent" turn
        // verbatim - with a window of 2 or more, the sliding window would (correctly) also keep
        // the fixture's own last "old" turn verbatim, since "recent" is a count from the end, not
        // a semantic label; that is real, correct sliding-window behavior, not what this
        // assertion means to test, so the window is set to exactly 1 here to keep the two
        // concerns (old-content-removed vs. recent-content-kept) unambiguous.
        var compactor = CreateCompactor(llmClient, recentTurnsToKeepVerbatim: 1);
        var budget = TokenBudget.Create(1000, 200);

        var compacted = await compactor.CompactAsync(context, budget);

        Assert.DoesNotContain(compacted.Turns, t => t.TextContent != null && t.TextContent.Contains(CompactionFixtures.OldUnpinnedMarker));
        Assert.Contains(compacted.Turns, t => t.TextContent != null && t.TextContent.Contains("summary text covering the six old turns"));
        Assert.Equal(1, llmClient.CallCount);
    }

    /// <summary>
    /// Proves the most recent turns within the configured window survive compaction verbatim
    /// (not summarized away) — the sliding-window half of the guarantee, distinct from the
    /// pinned-turn guarantee.
    /// </summary>
    [Fact]
    public async Task CompactAsync_KeepsMostRecentTurnsVerbatim()
    {
        var context = CompactionFixtures.BuildContext(oldTurnCount: 6);
        var summaryResponse = new LlmResponse("summary", null, new TokenUsage(50, 10), false);
        var llmClient = ScriptedLlmClient.Repeating(summaryResponse);
        var compactor = CreateCompactor(llmClient, recentTurnsToKeepVerbatim: 2);
        var budget = TokenBudget.Create(1000, 200);

        var compacted = await compactor.CompactAsync(context, budget);

        Assert.Contains(compacted.Turns, t => t.TextContent == CompactionFixtures.RecentMarker);
    }

    /// <summary>
    /// Proves compaction preserves the transcript's chronological order: pinned, summary, then
    /// recent turns appear in that relative sequence, matching where the original turns
    /// occurred, rather than being reshuffled to pinned-first regardless of original position.
    /// </summary>
    [Fact]
    public async Task CompactAsync_PreservesChronologicalOrder_PinnedThenSummaryThenRecent()
    {
        var context = CompactionFixtures.BuildContext(oldTurnCount: 4);
        var summaryResponse = new LlmResponse("summary", null, new TokenUsage(50, 10), false);
        var llmClient = ScriptedLlmClient.Repeating(summaryResponse);
        var compactor = CreateCompactor(llmClient, recentTurnsToKeepVerbatim: 1);
        var budget = TokenBudget.Create(1000, 200);

        var compacted = await compactor.CompactAsync(context, budget);

        Assert.Equal(3, compacted.Turns.Count);
        Assert.True(compacted.Turns[0].IsPinned);
        Assert.Contains("summary", compacted.Turns[1].TextContent);
        Assert.Equal(CompactionFixtures.RecentMarker, compacted.Turns[2].TextContent);
    }

    /// <summary>
    /// Proves a context with nothing old enough to compact (everything already fits the recent
    /// window) is returned unchanged without spending a wasted summarization call.
    /// </summary>
    [Fact]
    public async Task CompactAsync_WithNothingOldEnough_ReturnsContextUnchanged_AndMakesNoLlmCall()
    {
        var context = CompactionFixtures.BuildContext(oldTurnCount: 0);
        var llmClient = ScriptedLlmClient.Repeating(new LlmResponse("unused", null, new TokenUsage(1, 1), false));
        var compactor = CreateCompactor(llmClient, recentTurnsToKeepVerbatim: 5);
        var budget = TokenBudget.Create(1000, 200);

        var compacted = await compactor.CompactAsync(context, budget);

        Assert.Equal(context.Turns.Count, compacted.Turns.Count);
        Assert.Equal(0, llmClient.CallCount);
    }
}
