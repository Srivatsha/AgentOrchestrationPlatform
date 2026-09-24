// File: the output shape of IToolCallParser.Parse - deliberately an either/or (final answer XOR
// tool calls), enforced by the two factory methods below rather than left to callers to
// construct an invalid combination by hand.

using AgentPlatform.AgentHarness.Domain.ValueObjects;

namespace AgentPlatform.AgentHarness.Application.Models;

/// <summary>
/// The result of parsing an <see cref="LlmResponse"/>: either a final answer, or a non-empty set
/// of tool calls to invoke — never both.
/// </summary>
public sealed class ToolCallParseResult
{
    /// <summary><c>true</c> when this response is a final answer with no tool calls.</summary>
    public bool IsFinalAnswer { get; }

    /// <summary>The final answer text, when <see cref="IsFinalAnswer"/> is <c>true</c>; otherwise <c>null</c>.</summary>
    public string? FinalAnswerText { get; }

    /// <summary>The normalized tool calls to invoke, when <see cref="IsFinalAnswer"/> is <c>false</c>; otherwise empty.</summary>
    public IReadOnlyList<ParsedToolCall> ToolCalls { get; }

    /// <summary>Constructs a result in either shape — always called through <see cref="FinalAnswer"/> or <see cref="ToolCallRequest"/>, never directly.</summary>
    private ToolCallParseResult(bool isFinalAnswer, string? finalAnswerText, IReadOnlyList<ParsedToolCall> toolCalls)
    {
        IsFinalAnswer = isFinalAnswer;
        FinalAnswerText = finalAnswerText;
        ToolCalls = toolCalls;
    }

    /// <summary>Creates a final-answer result.</summary>
    /// <param name="finalAnswerText">The model's final answer text.</param>
    /// <returns>A <see cref="ToolCallParseResult"/> with <see cref="IsFinalAnswer"/> set to <c>true</c>.</returns>
    public static ToolCallParseResult FinalAnswer(string finalAnswerText) =>
        new(true, finalAnswerText, Array.Empty<ParsedToolCall>());

    /// <summary>Creates a tool-calls result.</summary>
    /// <param name="toolCalls">The normalized tool calls to invoke; must be non-empty.</param>
    /// <returns>A <see cref="ToolCallParseResult"/> with <see cref="IsFinalAnswer"/> set to <c>false</c>.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="toolCalls"/> is empty.</exception>
    public static ToolCallParseResult ToolCallRequest(IReadOnlyList<ParsedToolCall> toolCalls)
    {
        if (toolCalls.Count == 0)
        {
            throw new ArgumentException("A tool-call parse result must carry at least one tool call.", nameof(toolCalls));
        }

        return new ToolCallParseResult(false, null, toolCalls);
    }
}
