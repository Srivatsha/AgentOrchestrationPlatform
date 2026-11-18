// File: LastProjectOwnerException.cs
// Raised when a membership change would leave a project with no Project Owner member: removing the last
// owner, or changing the last owner's persona to anything other than Project Owner. An ownerless project can
// only be administered by a tenant Admin, so the guard keeps every project reachable by its own team.
// The guard applies to every actor, an Admin included (an Admin assigns a new owner first, then removes or
// demotes), and to archived projects alike (an archived project can be restored, so it must keep an owner).
// The HTTP layer maps this to 409 with the machine-readable code "last_project_owner".

namespace AgentPlatform.ProjectsService.Domain.Exceptions;

/// <summary>Thrown when a membership removal or persona change would leave a project without a Project Owner member.</summary>
public sealed class LastProjectOwnerException : Exception
{
    /// <summary>The machine-readable error code returned to API clients.</summary>
    public const string ErrorCode = "last_project_owner";

    /// <summary>The persona name that makes a project member an owner.</summary>
    public const string ProjectOwnerPersonaName = "Project Owner";

    /// <summary>The project that would be left ownerless.</summary>
    public Guid ProjectId { get; }

    /// <summary>The last owner whose removal or demotion was refused.</summary>
    public Guid UserId { get; }

    /// <summary>Creates the exception.</summary>
    /// <param name="projectId">The project that would be left ownerless.</param>
    /// <param name="userId">The last owner.</param>
    public LastProjectOwnerException(Guid projectId, Guid userId)
        : base("A project must keep at least one Project Owner. Assign another owner first, then remove or change this member.")
    {
        ProjectId = projectId;
        UserId = userId;
    }
}
