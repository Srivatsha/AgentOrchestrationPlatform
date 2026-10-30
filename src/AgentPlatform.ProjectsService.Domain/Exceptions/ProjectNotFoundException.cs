// File: ProjectNotFoundException.cs
// Thrown whenever a ProjectId fails to resolve within the caller's own tenant - whether because
// the id is genuinely nonexistent anywhere, or because it belongs to a different tenant. The two
// cases are deliberately collapsed into the same exception/message, per
// component-technical-specification.md §15's remarks on IProjectReader.FindAsync: "a cross-tenant
// project id can never be used to probe existence." This exception is used by the WRITE side
// (IProjectService.ArchiveAsync, IProjectMembershipService's methods), which must resolve a
// ProjectId before acting on it; the READ side (IProjectReader.FindAsync) expresses the identical
// rule without an exception at all, simply by returning null - see EfProjectReader.cs.

namespace AgentPlatform.ProjectsService.Domain.Exceptions;

/// <summary>Thrown when a <c>ProjectId</c> does not resolve to a project visible to the caller's
/// tenant - never distinguishable from "a different tenant's project," by design.</summary>
public sealed class ProjectNotFoundException : Exception
{
    /// <summary>The project id that failed to resolve.</summary>
    public Guid ProjectId { get; }

    /// <summary>Creates the exception for the given unresolved project id.</summary>
    /// <param name="projectId">The project id that failed to resolve in the caller's tenant.</param>
    public ProjectNotFoundException(Guid projectId)
        : base($"Project '{projectId}' was not found.")
    {
        ProjectId = projectId;
    }
}
