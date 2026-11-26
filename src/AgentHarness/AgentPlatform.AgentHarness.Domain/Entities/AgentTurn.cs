// File: one entry in an agent's reasoning transcript - a system/user message, an assistant
// response (possibly carrying tool calls), or a tool result appended back for the model to see.
// This is the unit IContextStore appends/reads and IContextCompactor reduces; giving it real
// behavior (token estimation, the "pinned" guarantee) rather than making it a bare DTO is what
// the Project structure convention means by "rich domain types... not just column-shaped records."

using AgentPlatform.AgentHarness.Domain.Enums;
using AgentPlatform.AgentHarness.Domain.ValueObjects;

namespace AgentPlatform.AgentHarness.Domain.Entities;

/// <summary>
/// A single turn in an <see cref="AgentContext"/>'s transcript.
/// </summary>
public sealed class AgentTurn
{
    /// <summary>A stable identifier for this turn within its owning context.</summary>
    public Guid TurnId { get; }

    /// <summary>Which party produced this turn.</summary>
    public AgentTurnRole Role { get; }

    /// <summary>The turn's free-text content, if any (an assistant turn that is pure tool calls may have none).</summary>
    public string? TextContent { get; }

    /// <summary>Tool calls the model requested in this turn, if <see cref="Role"/> is <see cref="AgentTurnRole.Assistant"/>.</summary>
    public IReadOnlyList<ParsedToolCall> ToolCalls { get; }

    /// <summary>Tool results carried by this turn, if <see cref="Role"/> is <see cref="AgentTurnRole.ToolResult"/>.</summary>
    public IReadOnlyList<ToolCallOutcome> ToolCallOutcomes { get; }

    /// <summary>
    /// When <c>true</c>, this turn must survive every <see cref="AgentContext"/> compaction pass
    /// regardless of age (e.g. the original task instructions) — see
    /// component-technical-specification.md §8's IContextCompactor Steps.
    /// </summary>
    public bool IsPinned { get; }

    /// <summary>When this turn was appended to its context, in UTC.</summary>
    public DateTimeOffset CreatedAtUtc { get; }

    /// <summary>
    /// The turn's contribution to its context's token budget — either a real figure reported by
    /// the LLM Gateway for an assistant turn, or a conservative heuristic estimate otherwise.
    /// </summary>
    public int EstimatedTokens { get; }

    /// <summary>Constructs a fully-formed turn — always called through the <see cref="Create"/> factory, never directly.</summary>
    private AgentTurn(
        Guid turnId,
        AgentTurnRole role,
        string? textContent,
        IReadOnlyList<ParsedToolCall> toolCalls,
        IReadOnlyList<ToolCallOutcome> toolCallOutcomes,
        bool isPinned,
        DateTimeOffset createdAtUtc,
        int estimatedTokens)
    {
        TurnId = turnId;
        Role = role;
        TextContent = textContent;
        ToolCalls = toolCalls;
        ToolCallOutcomes = toolCallOutcomes;
        IsPinned = isPinned;
        CreatedAtUtc = createdAtUtc;
        EstimatedTokens = estimatedTokens;
    }

    /// <summary>
    /// Creates a new <see cref="AgentTurn"/>, estimating its token footprint unless the caller
    /// already knows the exact figure (e.g. an assistant turn whose real usage the Gateway reported).
    /// </summary>
    /// <param name="role">Which party produced this turn.</param>
    /// <param name="textContent">The turn's free-text content, if any.</param>
    /// <param name="isPinned">Whether this turn must survive every compaction pass.</param>
    /// <param name="toolCalls">Tool calls carried by this turn, if any.</param>
    /// <param name="toolCallOutcomes">Tool results carried by this turn, if any.</param>
    /// <param name="knownTokenCount">
    /// A caller-supplied, authoritative token count (e.g. from <c>LlmResponse.Usage</c>) that
    /// skips the heuristic estimate entirely when provided.
    /// </param>
    /// <returns>A new, immutable <see cref="AgentTurn"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. If the caller supplied an authoritative token count, use it verbatim — it is always
    ///    more accurate than a heuristic.
    /// 2. Otherwise, estimate tokens from the text content plus every tool call's arguments and
    ///    every tool result's payload, using a conservative characters-per-token heuristic. This
    ///    is intentionally approximate: the harness's budget check only needs to know it is
    ///    *roughly* over or under budget before spending a real network call to find out exactly.
    /// </remarks>
    public static AgentTurn Create(
        AgentTurnRole role,
        string? textContent,
        bool isPinned = false,
        IReadOnlyList<ParsedToolCall>? toolCalls = null,
        IReadOnlyList<ToolCallOutcome>? toolCallOutcomes = null,
        int? knownTokenCount = null)
    {
        var calls = toolCalls ?? Array.Empty<ParsedToolCall>();
        var outcomes = toolCallOutcomes ?? Array.Empty<ToolCallOutcome>();

        var estimated = knownTokenCount ?? EstimateTokens(textContent, calls, outcomes);

        return new AgentTurn(
            Guid.NewGuid(),
            role,
            textContent,
            calls,
            outcomes,
            isPinned,
            DateTimeOffset.UtcNow,
            estimated);
    }

    /// <summary>Returns a copy of this turn carrying different tool results, with its id, time and every other member kept (no clock, no new identity).</summary>
    /// <param name="outcomes">The replacement tool results.</param>
    /// <returns>The copy, with the token estimate recomputed from the new results.</returns>
    /// <remarks>Steps: 1. Reuse every member as is. 2. Recompute the heuristic token estimate for the new results.</remarks>
    public AgentTurn WithToolCallOutcomes(IReadOnlyList<ToolCallOutcome> outcomes) =>
        new(TurnId, Role, TextContent, ToolCalls, outcomes, IsPinned, CreatedAtUtc, EstimateTokens(TextContent, ToolCalls, outcomes));

    /// <summary>
    /// A conservative characters-per-token heuristic (roughly 4 characters per token, the same
    /// rule of thumb widely used for pre-flight budget checks before an exact provider count is
    /// available) applied across a turn's text, tool call arguments, and tool result payloads.
    /// </summary>
    /// <param name="textContent">The turn's free-text content, if any.</param>
    /// <param name="toolCalls">The turn's tool calls, if any.</param>
    /// <param name="toolCallOutcomes">The turn's tool results, if any.</param>
    /// <returns>An estimated token count, never negative, at least 1 for any non-empty turn.</returns>
    private static int EstimateTokens(
        string? textContent,
        IReadOnlyList<ParsedToolCall> toolCalls,
        IReadOnlyList<ToolCallOutcome> toolCallOutcomes)
    {
        var characterCount = textContent?.Length ?? 0;
        characterCount += toolCalls.Sum(call => call.ToolName.Length + call.ArgumentsJson.Length);
        characterCount += toolCallOutcomes.Sum(outcome => outcome.ResultJson.Length);

        if (characterCount == 0)
        {
            return 0;
        }

        return Math.Max(1, characterCount / 4);
    }
}
