// File: WorkflowVersionNotPromotableException.cs
// Autosave deliberately stores incomplete graphs, so "it was saved" says nothing about whether a
// version is fit to run. Promotion is the gate, and this is its refusal. The message is shown to
// people as is, so it names nodes rather than ids of anything internal.

using AgentPlatform.WorkflowRegistry.Domain.Entities;

namespace AgentPlatform.WorkflowRegistry.Domain.Exceptions;

/// <summary>Thrown when a version has problems that must be fixed before it can be promoted.</summary>
public sealed class WorkflowVersionNotPromotableException : Exception
{
    /// <summary>Creates the exception with every problem found, not just the first, so one fix-and-retry can clear them all.</summary>
    /// <param name="issues">The blocking problems.</param>
    public WorkflowVersionNotPromotableException(IReadOnlyList<PromotionIssue> issues)
        : base($"This version can't be promoted yet: {string.Join(" ", issues.Select(i => i.Message))}")
    {
        Issues = issues;
    }

    /// <summary>The blocking problems.</summary>
    public IReadOnlyList<PromotionIssue> Issues { get; }
}
