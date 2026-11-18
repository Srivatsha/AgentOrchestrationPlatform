// File: one labeled chunk of an AssembledPrompt - the unit the prompt-cache-friendly ordering
// rule actually operates on. Kept as an explicit, inspectable list (rather than flattening
// straight to a string) specifically so a test can assert "every Stable segment precedes every
// Volatile segment" mechanically, per this chunk's own DoD: "a lint rule, not a convention
// people remember by hand."

namespace AgentPlatform.AgentHarness.Application.Models;

/// <summary>Whether a prompt segment's content is expected to repeat identically across calls (cache-friendly) or change every call.</summary>
public enum PromptSegmentKind
{
    /// <summary>Content that repeats identically across iterations within a turn sequence (system instructions, tool schemas).</summary>
    Stable,

    /// <summary>Content that changes every iteration (the growing transcript).</summary>
    Volatile
}

/// <summary>One labeled section of an assembled prompt.</summary>
/// <param name="Kind">Whether this segment is cache-friendly stable content or per-call volatile content.</param>
/// <param name="Text">The segment's rendered text.</param>
public sealed record PromptSegment(PromptSegmentKind Kind, string Text);
