// File: the one IPromptAssembler implementation this chunk ships - renders system instructions
// and tool schemas as Stable segments first, then the growing transcript as Volatile segments,
// per component-technical-specification.md §8's ordering requirement. System-role turns are
// deliberately skipped when rendering the transcript: system instructions are already rendered
// once, here, as their own dedicated stable segment (see AgentHarnessService's remarks on why
// they are never also stored as a context turn) - a System-role turn only ever appears in
// context as a compaction summary marker (see Infrastructure/Compaction/SlidingWindowContextCompactor.cs),
// which IS meant to be rendered like any other transcript turn.

using System.Text;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentHarness.Domain.Enums;

namespace AgentPlatform.AgentHarness.Infrastructure.PromptAssembly;

/// <summary>Assembles prompts with stable content first and volatile content last, for Gateway-side prompt-cache hits.</summary>
public sealed class CacheFriendlyPromptAssembler : IPromptAssembler
{
    /// <summary>
    /// Assembles a prompt from the given context and static instruction/tool-schema material.
    /// </summary>
    /// <param name="context">The current, already-budget-checked context to render.</param>
    /// <param name="systemInstructions">The node's static system instructions (stable content).</param>
    /// <param name="toolSchemas">The tool schemas available to this turn (stable content).</param>
    /// <returns>An assembled prompt whose segments are ordered stable-first, volatile-last.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Emit the system instructions segment first, tagged Stable.
    /// 2. Emit the tool schemas segment next (only if any are configured), tagged Stable.
    /// 3. Emit one segment per transcript turn, oldest first, tagged Volatile — a compaction
    ///    summary turn (System role, injected by IContextCompactor) is rendered like any other
    ///    turn here, since by the time it exists it is itself part of the growing, volatile
    ///    transcript, not the node's static instructions.
    /// </remarks>
    public AssembledPrompt Assemble(AgentContext context, string systemInstructions, IReadOnlyList<string> toolSchemas)
    {
        var segments = new List<PromptSegment>
        {
            new(PromptSegmentKind.Stable, $"SYSTEM INSTRUCTIONS:\n{systemInstructions}")
        };

        if (toolSchemas.Count > 0)
        {
            segments.Add(new PromptSegment(PromptSegmentKind.Stable, $"AVAILABLE TOOLS:\n{string.Join("\n", toolSchemas)}"));
        }

        foreach (var turn in context.Turns)
        {
            segments.Add(new PromptSegment(PromptSegmentKind.Volatile, RenderTurn(turn)));
        }

        return new AssembledPrompt(segments);
    }

    /// <summary>
    /// Renders a single transcript turn into its textual prompt form.
    /// </summary>
    /// <param name="turn">The turn to render.</param>
    /// <returns>The turn's rendered text.</returns>
    private static string RenderTurn(AgentTurn turn)
    {
        switch (turn.Role)
        {
            case AgentTurnRole.System:
                return $"[compacted-summary] {turn.TextContent}";
            case AgentTurnRole.User:
                return $"[user] {turn.TextContent}";
            case AgentTurnRole.Assistant when turn.ToolCalls.Count > 0:
                var callDescriptions = string.Join(", ", turn.ToolCalls.Select(c => $"{c.ToolName}({c.ArgumentsJson})"));
                return $"[assistant] requested tool call(s): {callDescriptions}";
            case AgentTurnRole.Assistant:
                return $"[assistant] {turn.TextContent}";
            case AgentTurnRole.ToolResult:
                var builder = new StringBuilder("[tool-result]");
                foreach (var outcome in turn.ToolCallOutcomes)
                {
                    builder.Append(' ').Append(outcome.ToolCallId).Append('=')
                        .Append(outcome.Succeeded ? "ok:" : "error:").Append(outcome.ResultJson);
                }

                return builder.ToString();
            default:
                return turn.TextContent ?? string.Empty;
        }
    }
}
