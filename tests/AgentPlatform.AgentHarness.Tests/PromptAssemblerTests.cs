// File: tests for CacheFriendlyPromptAssembler's stable-first/volatile-last ordering guarantee -
// component-technical-specification.md §8's "lint rule, not a convention people remember by
// hand" requirement, made mechanically checkable via AssembledPrompt.IsStableBeforeVolatile.

using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentHarness.Domain.Enums;
using AgentPlatform.AgentHarness.Infrastructure.PromptAssembly;
using Xunit;

namespace AgentPlatform.AgentHarness.Tests;

/// <summary>Tests for <see cref="CacheFriendlyPromptAssembler"/>.</summary>
public class PromptAssemblerTests
{
    /// <summary>Proves a simple context with one pinned and one unpinned turn still assembles with every stable segment before every volatile one.</summary>
    [Fact]
    public void Assemble_PutsSystemInstructionsAndToolSchemas_BeforeTranscriptTurns()
    {
        var context = new AgentContext(Guid.NewGuid(), "node-1", Guid.NewGuid());
        context = context.WithAppendedTurn(AgentTurn.Create(AgentTurnRole.User, "hello", isPinned: true));
        context = context.WithAppendedTurn(AgentTurn.Create(AgentTurnRole.Assistant, "hi there"));

        var assembler = new CacheFriendlyPromptAssembler();

        var assembled = assembler.Assemble(context, "Be helpful.", new[] { "{\"name\":\"lookup\"}" });

        Assert.True(assembled.IsStableBeforeVolatile());
    }

    /// <summary>Proves the stable-first/volatile-last ordering holds even as the transcript grows to many turns, and that the segment count matches exactly what should have been emitted.</summary>
    [Fact]
    public void Assemble_WithGrowingTranscript_StillKeepsStableSegmentsFirst_AcrossManyTurns()
    {
        var context = new AgentContext(Guid.NewGuid(), "node-1", Guid.NewGuid());
        for (var i = 0; i < 20; i++)
        {
            context = context.WithAppendedTurn(AgentTurn.Create(AgentTurnRole.Assistant, $"turn {i}"));
        }

        var assembler = new CacheFriendlyPromptAssembler();
        var assembled = assembler.Assemble(context, "Be helpful.", Array.Empty<string>());

        Assert.True(assembled.IsStableBeforeVolatile());
        // Two stable segments (system instructions; no tool-schemas segment since none were supplied) + 20 volatile turns.
        Assert.Equal(21, assembled.Segments.Count);
    }

    /// <summary>
    /// Regression guard for the duplication this component's own design note calls out: system
    /// instructions are rendered exactly once, as their own stable segment, never also
    /// re-rendered from a context turn (the pinned turn in context is the task input, a
    /// User-role turn, never a System-role one — see AgentHarnessService's remarks).
    /// </summary>
    [Fact]
    public void Assemble_SystemInstructionsSegment_IsNotDuplicated_EvenThoughATaskTurnIsPinnedInContext()
    {
        var context = new AgentContext(Guid.NewGuid(), "node-1", Guid.NewGuid());
        context = context.WithAppendedTurn(AgentTurn.Create(AgentTurnRole.User, "Do the task.", isPinned: true));

        var assembler = new CacheFriendlyPromptAssembler();
        var assembled = assembler.Assemble(context, "Be helpful and concise.", Array.Empty<string>());

        var occurrences = assembled.Segments.Count(s => s.Text.Contains("Be helpful and concise."));
        Assert.Equal(1, occurrences);
    }
}
