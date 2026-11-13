// File: the output of IPromptAssembler.Assemble - an ordered list of segments plus the
// flattened text actually sent to ILlmClient, so both the "is the ordering right" test and the
// "is the final text right" test have exactly what they need without recomputing anything.

namespace AgentPlatform.AgentHarness.Application.Models;

/// <summary>
/// A prompt assembled by <see cref="Interfaces.IPromptAssembler"/>, retaining its segment
/// boundaries so the stable-first/volatile-last ordering rule remains independently verifiable.
/// </summary>
public sealed class AssembledPrompt
{
    /// <summary>The prompt's segments, in the exact order they were assembled.</summary>
    public IReadOnlyList<PromptSegment> Segments { get; }

    /// <summary>The segments concatenated into the final text sent to the model.</summary>
    public string FlattenedText { get; }

    /// <summary>
    /// The same prompt as typed role messages (system instructions, user task, assistant tool calls, tool results).
    /// Agent runs send this list; harness.turn sends <see cref="FlattenedText"/> as one user message, exactly as before.
    /// </summary>
    public IReadOnlyList<PromptMessage> Messages { get; }

    /// <summary>
    /// Creates an assembled prompt from its ordered segments.
    /// </summary>
    /// <param name="segments">The prompt's segments, stable content first, volatile content last.</param>
    /// <param name="messages">The typed role messages for the same prompt; empty when the assembler does not produce them.</param>
    public AssembledPrompt(IReadOnlyList<PromptSegment> segments, IReadOnlyList<PromptMessage>? messages = null)
    {
        Segments = segments;
        Messages = messages ?? Array.Empty<PromptMessage>();
        FlattenedText = string.Join("\n\n", segments.Select(s => s.Text));
    }

    /// <summary>
    /// Reports whether every <see cref="PromptSegmentKind.Stable"/> segment precedes every
    /// <see cref="PromptSegmentKind.Volatile"/> segment — the cache-friendly ordering guarantee
    /// component-technical-specification.md §8 requires, expressed as a checkable predicate
    /// rather than left implicit in assembly order.
    /// </summary>
    /// <returns><c>true</c> if no Stable segment appears after any Volatile segment.</returns>
    public bool IsStableBeforeVolatile()
    {
        var seenVolatile = false;
        foreach (var segment in Segments)
        {
            if (segment.Kind == PromptSegmentKind.Volatile)
            {
                seenVolatile = true;
            }
            else if (seenVolatile)
            {
                return false;
            }
        }

        return true;
    }
}
