// File: ProjectId.cs
// Strongly-typed identifier for a projects.Projects row. Kept local to this component rather than
// referencing a shared kernel - none exists yet, matching build-approvals-hitl's ApprovalTaskId.cs
// and build-workflow-registry's own identically-reasoned identifier value objects.

namespace AgentPlatform.ProjectsService.Domain.ValueObjects;

/// <summary>
/// Immutable, equality-by-value identifier for a project (<c>projects.Projects.ProjectId</c>).
/// </summary>
public readonly record struct ProjectId
{
    /// <summary>The underlying GUID value. Never <see cref="Guid.Empty"/> for a validly
    /// constructed instance.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates a <see cref="ProjectId"/> wrapping the given GUID.
    /// </summary>
    /// <param name="value">The project's GUID primary key. Must not be <see cref="Guid.Empty"/>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is
    /// <see cref="Guid.Empty"/>.</exception>
    public ProjectId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("A project identifier cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>
    /// Generates a brand-new, random <see cref="ProjectId"/>. Used when creating a new project
    /// row - the database's own <c>DEFAULT NEWID()</c> is never relied upon, so the application
    /// layer always knows the new id synchronously, without a round-trip read-back.
    /// </summary>
    public static ProjectId New() => new(Guid.NewGuid());

    /// <summary>Returns the canonical GUID string form of this identifier.</summary>
    public override string ToString() => Value.ToString();
}
