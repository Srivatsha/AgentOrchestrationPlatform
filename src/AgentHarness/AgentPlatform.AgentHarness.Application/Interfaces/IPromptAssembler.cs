// File: turns an AgentContext into the actual request the Harness sends the Gateway, in a
// specific, load-bearing order. component-technical-specification.md §8 fixes the ordering rule
// in prose (RunTurnAsync Steps, step 2) without giving this interface a full C# signature of its
// own - this file is this chunk's own resolution of that gap, designed so the ordering rule
// itself is enforceable by a test rather than trusted to a hand-written assembler always
// remembering it (see this chunk's own SKILL.md DoD: "a lint rule, not a convention people
// remember by hand").

using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentHarness.Domain.Entities;

namespace AgentPlatform.AgentHarness.Application.Interfaces;

/// <summary>
/// Builds the prompt sent to <see cref="ILlmClient"/> from an <see cref="AgentContext"/>, with
/// stable content ordered before volatile content to maximize the Gateway's prompt-cache hits.
/// </summary>
public interface IPromptAssembler
{
    /// <summary>
    /// Assembles a prompt from the given context and static instruction/tool-schema material.
    /// </summary>
    /// <param name="context">The current, already-budget-checked context to render.</param>
    /// <param name="systemInstructions">The node's static system instructions (stable content).</param>
    /// <param name="toolSchemas">The tool schemas available to this turn (stable content).</param>
    /// <returns>
    /// An <see cref="AssembledPrompt"/> whose segments are ordered stable-first, volatile-last —
    /// see <see cref="PromptSegment"/>.
    /// </returns>
    /// <remarks>
    /// Steps:
    /// 1. Emit the system instructions segment first, tagged Stable.
    /// 2. Emit the tool schemas segment next, tagged Stable — schemas rarely change within a
    ///    turn sequence, so this segment sits immediately after instructions to keep the stable
    ///    prefix as long and as cache-hit-friendly as possible at the Gateway.
    /// 3. Emit one segment per transcript turn, oldest first, tagged Volatile — this is the part
    ///    of the prompt that grows and changes every iteration, so it always sits last.
    /// </remarks>
    AssembledPrompt Assemble(AgentContext context, string systemInstructions, IReadOnlyList<string> toolSchemas);
}
