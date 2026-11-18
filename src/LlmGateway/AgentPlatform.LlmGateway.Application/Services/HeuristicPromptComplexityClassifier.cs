// File: HeuristicPromptComplexityClassifier.cs
// The real, default IPromptComplexityClassifier. Deliberately a deterministic, inspectable
// heuristic over plain text - never a second LLM call to "ask a model how complex the prompt is,"
// which would add real latency and cost to every turn just to decide which model handles the turn,
// defeating the point of a cheap-vs-frontier split. Every signal below is a simple, logged,
// unit-tested rule - there is no hidden scoring model to audit.

using AgentPlatform.LlmGateway.Application.Dtos;

namespace AgentPlatform.LlmGateway.Application.Services;

/// <summary>
/// The default <see cref="IPromptComplexityClassifier"/>: a small set of deterministic rules over
/// the conversation's text, never a second LLM call.
/// </summary>
public sealed class HeuristicPromptComplexityClassifier : AgentPlatform.LlmGateway.Application.Interfaces.IPromptComplexityClassifier
{
    /// <summary>The cheap/fast tier - short, narrow requests (e.g. "rename this node to X").</summary>
    public const string SimpleHint = "classification";

    /// <summary>The frontier tier - requests needing broader reasoning over more context.</summary>
    public const string ComplexHint = "deep-reasoning";

    /// <summary>
    /// Above this total conversation character count (every message, including any system-role
    /// context such as an embedded workflow graph), the conversation is classified complex
    /// regardless of wording - a large graph or a long conversation already needs a model that can
    /// hold more context coherently, independent of what the latest message happens to say.
    /// </summary>
    private const int ComplexTotalLengthThreshold = 4000;

    /// <summary>
    /// Above this length, the LATEST message alone (even without a keyword match) is treated as a
    /// detailed, multi-part request rather than a short one-off question.
    /// </summary>
    private const int ComplexLatestMessageLengthThreshold = 400;

    /// <summary>
    /// Case-insensitive substrings in the latest user-authored message that signal a request
    /// spanning multiple nodes/edges, structural change, or open-ended reasoning - as opposed to a
    /// single, narrow lookup or edit. Kept short and reviewable, not an exhaustive NLP model.
    /// </summary>
    private static readonly string[] ComplexSignalPhrases =
    {
        "redesign", "restructure", "refactor", "rearchitect", "re-architect",
        "explain the whole", "explain this entire", "walk me through", "review this workflow",
        "review the whole", "optimi", "why does", "why is", "what's wrong", "what is wrong",
        "debug", "troubleshoot", "design a", "plan out", "multiple nodes", "several nodes",
        "add error handling", "add retry", "add a loop", "entire workflow", "whole workflow",
    };

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. If the conversation's total text (every message, including the embedded-graph system
    ///    message) exceeds <see cref="ComplexTotalLengthThreshold"/>, classify complex outright -
    ///    there is already enough context in play that a cheap/fast model is the wrong fit
    ///    regardless of the specific wording of the latest turn.
    /// 2. Otherwise, inspect the latest "user"-role message only (what the author just typed, not
    ///    the system-injected graph or prior assistant replies): classify complex if it is itself
    ///    long (<see cref="ComplexLatestMessageLengthThreshold"/>) or contains any of
    ///    <see cref="ComplexSignalPhrases"/>.
    /// 3. Otherwise, classify simple - the common case for short, narrow requests.
    /// </remarks>
    public string Classify(IReadOnlyList<LlmMessage> messages)
    {
        var totalLength = messages.Sum(m => m.Content.Length);
        if (totalLength > ComplexTotalLengthThreshold)
        {
            return ComplexHint;
        }

        var latestUserMessage = messages.LastOrDefault(m => m.Role == "user")?.Content ?? string.Empty;

        if (latestUserMessage.Length > ComplexLatestMessageLengthThreshold)
        {
            return ComplexHint;
        }

        if (ComplexSignalPhrases.Any(phrase => latestUserMessage.Contains(phrase, StringComparison.OrdinalIgnoreCase)))
        {
            return ComplexHint;
        }

        return SimpleHint;
    }
}
