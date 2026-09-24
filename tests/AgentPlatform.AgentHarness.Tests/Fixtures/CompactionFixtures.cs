// File: a fixed transcript fixture for the compaction information-loss test - a deliberately
// distinctive, greppable marker string per turn so a test can assert exactly which turns survive
// a compaction pass verbatim and which do not, rather than eyeballing prose.

using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentHarness.Domain.Enums;

namespace AgentPlatform.AgentHarness.Tests.Fixtures;

/// <summary>Builds the fixed transcript fixture used by the compaction information-loss test.</summary>
public static class CompactionFixtures
{
    /// <summary>The exact, greppable marker text of the pinned task-instructions turn — must survive every compaction pass.</summary>
    public const string PinnedMarker = "PINNED-TASK-MARKER-f7c3";

    /// <summary>The exact, greppable marker text of an old, unpinned turn — must NOT survive verbatim once compacted.</summary>
    public const string OldUnpinnedMarker = "OLD-UNPINNED-MARKER-91ab";

    /// <summary>The exact, greppable marker text of the most recent turn — must survive verbatim (inside the "recent" window).</summary>
    public const string RecentMarker = "RECENT-MARKER-2d4e";

    /// <summary>
    /// Builds a context with one pinned task turn, several old unpinned turns (all carrying
    /// <see cref="OldUnpinnedMarker"/>), and one recent turn (carrying <see cref="RecentMarker"/>).
    /// </summary>
    /// <param name="oldTurnCount">How many old, unpinned turns to generate before the recent one.</param>
    /// <returns>The fixture context, ready to pass into <c>IContextCompactor.CompactAsync</c>.</returns>
    public static AgentContext BuildContext(int oldTurnCount = 6)
    {
        var runId = Guid.NewGuid();
        var context = new AgentContext(runId, "fixture-node", Guid.NewGuid());

        var pinnedTurn = AgentTurn.Create(AgentTurnRole.User, PinnedMarker, isPinned: true);
        context = context.WithAppendedTurn(pinnedTurn);

        for (var i = 0; i < oldTurnCount; i++)
        {
            var oldTurn = AgentTurn.Create(AgentTurnRole.Assistant, $"{OldUnpinnedMarker}-{i}");
            context = context.WithAppendedTurn(oldTurn);
        }

        var recentTurn = AgentTurn.Create(AgentTurnRole.Assistant, RecentMarker);
        context = context.WithAppendedTurn(recentTurn);

        return context;
    }
}
