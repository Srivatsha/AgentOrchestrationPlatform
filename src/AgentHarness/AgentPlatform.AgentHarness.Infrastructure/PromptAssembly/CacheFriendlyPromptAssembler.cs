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
    /// 4. Build the typed role messages for the same prompt (see BuildMessages): the one System message holds only the
    ///    instructions, tool results are Tool messages. The flattened text and the typed list are two views of one prompt.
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

        return new AssembledPrompt(segments, BuildMessages(context, systemInstructions));
    }

    /// <summary>
    /// Builds the typed role messages for an agent run: system instructions, then one message per transcript entry.
    /// </summary>
    /// <param name="context">The context to render.</param>
    /// <param name="systemInstructions">The node's static system instructions.</param>
    /// <returns>The messages, oldest first.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The only System message is the node's own instructions (tool schemas travel as typed tool definitions on the request, not as text).
    /// 2. A User turn is a User message. A compaction summary (System-role turn) is also a User message: it is derived from
    ///    transcript data, including tool results, so it must never gain instruction authority.
    /// 3. An Assistant turn is an Assistant message carrying its tool calls, if any. A ToolResult turn is one Tool message per outcome,
    ///    each with the id of the call it answers and an error flag when the call failed or was refused.
    /// 4. Providers reject a tool result with no matching call and a call with no result, which compaction could in principle produce;
    ///    so unmatched Tool messages are dropped and calls with no later result are removed (an assistant message left empty is dropped).
    /// </remarks>
    private static IReadOnlyList<PromptMessage> BuildMessages(AgentContext context, string systemInstructions)
    {
        var messages = new List<PromptMessage> { new(PromptMessageRole.System, systemInstructions) };
        foreach (var turn in context.Turns)
        {
            switch (turn.Role)
            {
                case AgentTurnRole.System:
                case AgentTurnRole.User:
                    messages.Add(new PromptMessage(PromptMessageRole.User, turn.TextContent ?? string.Empty));
                    break;
                case AgentTurnRole.Assistant:
                    messages.Add(new PromptMessage(
                        PromptMessageRole.Assistant,
                        turn.TextContent ?? string.Empty,
                        turn.ToolCalls.Count > 0 ? turn.ToolCalls : null));
                    break;
                case AgentTurnRole.ToolResult:
                    foreach (var outcome in turn.ToolCallOutcomes)
                    {
                        messages.Add(new PromptMessage(
                            PromptMessageRole.Tool, outcome.ResultJson, ToolCallId: outcome.ToolCallId, IsToolError: !outcome.Succeeded));
                    }

                    break;
            }
        }

        return EnforceCallResultPairing(messages);
    }

    /// <summary>Keeps tool calls and tool results paired: drops results with no earlier call and removes calls with no later result.</summary>
    /// <param name="messages">The messages in order.</param>
    /// <returns>The messages with every remaining call answered and every remaining result matched.</returns>
    private static IReadOnlyList<PromptMessage> EnforceCallResultPairing(List<PromptMessage> messages)
    {
        var calledIds = new HashSet<string>(StringComparer.Ordinal);
        var answeredIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var message in messages)
        {
            if (message.Role == PromptMessageRole.Assistant && message.ToolCalls is not null)
            {
                foreach (var call in message.ToolCalls)
                {
                    calledIds.Add(call.ToolCallId);
                }
            }
            else if (message.Role == PromptMessageRole.Tool && message.ToolCallId is not null && calledIds.Contains(message.ToolCallId))
            {
                answeredIds.Add(message.ToolCallId);
            }
        }

        var paired = new List<PromptMessage>(messages.Count);
        var seenCalls = new HashSet<string>(StringComparer.Ordinal);
        foreach (var message in messages)
        {
            if (message.Role == PromptMessageRole.Assistant && message.ToolCalls is not null)
            {
                var kept = message.ToolCalls.Where(c => answeredIds.Contains(c.ToolCallId)).ToList();
                foreach (var call in kept)
                {
                    seenCalls.Add(call.ToolCallId);
                }

                if (kept.Count > 0)
                {
                    paired.Add(message with { ToolCalls = kept });
                }
                else if (message.Content.Length > 0)
                {
                    paired.Add(message with { ToolCalls = null });
                }
            }
            else if (message.Role == PromptMessageRole.Tool)
            {
                if (message.ToolCallId is not null && seenCalls.Contains(message.ToolCallId))
                {
                    paired.Add(message);
                }
            }
            else
            {
                paired.Add(message);
            }
        }

        return paired;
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
