// File: ApprovalTaskId.cs
// This chunk's own local mirror of what will become AgentPlatform.ApprovalsHitl.Domain's own
// ApprovalTaskId, needed because this chunk's dispatch brief requires coding against
// build-approvals-hitl's IApprovalTaskService SIGNATURE from component-technical-specification.md
// §5 (a concurrent Tier 2 sibling, not guaranteed finished - master-build-orchestrator/SKILL.md
// point 3) without depending on its implementation, and that sibling's own Application/Domain
// projects do not exist on disk yet at the time this chunk was built. See
// Application/Interfaces/IApprovalTaskService.cs's own file header for the full account of what
// this mirror does and does not cover, and how it is expected to be superseded.

namespace AgentPlatform.WebApiGateway.Domain.ValueObjects;

/// <summary>Identifier for a <c>hitl.ApprovalTasks</c> row, mirroring the Approvals/HITL component's own type.</summary>
public readonly record struct ApprovalTaskId
{
    /// <summary>The underlying GUID value. Never <see cref="Guid.Empty"/> for a validly
    /// constructed instance.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates an <see cref="ApprovalTaskId"/> wrapping the given GUID.
    /// </summary>
    /// <param name="value">The task's GUID primary key. Must not be <see cref="Guid.Empty"/>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is
    /// <see cref="Guid.Empty"/>.</exception>
    public ApprovalTaskId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("An approval task identifier cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>
    /// Parses a caller-supplied string (e.g. a route value) into an <see cref="ApprovalTaskId"/>.
    /// </summary>
    /// <param name="value">The candidate string.</param>
    /// <param name="taskId">The parsed <see cref="ApprovalTaskId"/> on success; <c>default</c> otherwise.</param>
    /// <returns><c>true</c> if <paramref name="value"/> was a well-formed, non-empty GUID.</returns>
    public static bool TryParse(string? value, out ApprovalTaskId taskId)
    {
        if (Guid.TryParse(value, out var guid) && guid != Guid.Empty)
        {
            taskId = new ApprovalTaskId(guid);
            return true;
        }

        taskId = default;
        return false;
    }

    /// <summary>Returns the canonical GUID string form of this identifier.</summary>
    public override string ToString() => Value.ToString();
}
