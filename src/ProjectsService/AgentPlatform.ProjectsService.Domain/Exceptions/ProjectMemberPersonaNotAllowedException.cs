// File: ProjectMemberPersonaNotAllowedException.cs
// Raised when a project membership grant names a persona that may not be a project member persona. A member
// carries Project Owner, Author, Approver, Viewer or Operator (Operator added 2026-11-29); Admin is a tenant-wide persona assigned through the user
// directory, never a per-project grant (a project grant of Admin would otherwise hand a project owner the
// tenant administrator right that the access policy keys off).

namespace AgentPlatform.ProjectsService.Domain.Exceptions;

/// <summary>Thrown when the persona of a project membership grant is not one of the allowed member personas.</summary>
public sealed class ProjectMemberPersonaNotAllowedException : Exception
{
    /// <summary>The persona names a project member may carry.</summary>
    public static readonly IReadOnlyList<string> AllowedPersonaNames = new[] { "Project Owner", "Author", "Approver", "Viewer", "Operator" };

    /// <summary>The refused persona id.</summary>
    public Guid PersonaRoleId { get; }

    /// <summary>Creates the exception.</summary>
    /// <param name="personaRoleId">The refused persona id.</param>
    public ProjectMemberPersonaNotAllowedException(Guid personaRoleId)
        : base("A project member's persona must be Project Owner, Author, Approver, Viewer or Operator.")
    {
        PersonaRoleId = personaRoleId;
    }
}
