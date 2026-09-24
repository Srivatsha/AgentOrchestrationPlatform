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
    /// Creates an assembled prompt from its ordered segments.
    /// </summary>
    /// <param name="segments">The prompt's segments, stable content first, volatile content last.</param>
    public AssembledPrompt(IReadOnlyList<PromptSegment> segments)
    {
        Segments = segments;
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
