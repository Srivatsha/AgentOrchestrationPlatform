// File: ProjectAccessScope.cs
// The answer to "which projects may this caller see and act in": either everything in the tenant (a
// tenant Admin) or an explicit set of project ids (the projects the caller is a member of). Lists use it
// to filter in the query; single-item checks use Allows. It carries no tenant or user id: it is only
// ever built by IProjectAccessPolicy from the validated token's tenant and user.

namespace AgentPlatform.ProjectsService.Application.Models;

/// <summary>The set of projects a caller may access: unrestricted (tenant Admin) or an explicit id set.</summary>
public sealed class ProjectAccessScope
{
    private readonly HashSet<Guid> _ids;

    /// <summary>Builds a scope; reachable only through the static factories.</summary>
    /// <param name="unrestricted">True when every project is allowed.</param>
    /// <param name="ids">The allowed project ids (ignored when unrestricted).</param>
    private ProjectAccessScope(bool unrestricted, IEnumerable<Guid> ids)
    {
        Unrestricted = unrestricted;
        _ids = new HashSet<Guid>(ids);
    }

    /// <summary>True for a tenant Admin: every project of the tenant is accessible and list queries are not filtered.</summary>
    public bool Unrestricted { get; }

    /// <summary>The accessible project ids when restricted (empty for an Admin, who is not enumerated).</summary>
    public IReadOnlyCollection<Guid> ProjectIds => _ids;

    /// <summary>The scope of a tenant Admin.</summary>
    /// <returns>An unrestricted scope.</returns>
    public static ProjectAccessScope All() => new(true, Array.Empty<Guid>());

    /// <summary>The scope of a non-Admin: exactly the projects they are a member of.</summary>
    /// <param name="projectIds">The member project ids.</param>
    /// <returns>A restricted scope.</returns>
    public static ProjectAccessScope Only(IEnumerable<Guid> projectIds) => new(false, projectIds);

    /// <summary>Whether one project falls in the scope.</summary>
    /// <param name="projectId">The project (already confirmed to belong to the tenant).</param>
    /// <returns>True when the scope is unrestricted or contains the id.</returns>
    public bool Allows(Guid projectId) => Unrestricted || _ids.Contains(projectId);

    /// <summary>Whether a resource that may have no project falls in the scope; a resource with no project is always visible (owner decision: unchanged behaviour).</summary>
    /// <param name="projectId">The resource's project, or null for "no project".</param>
    /// <returns>True for a null project, or when <see cref="Allows"/> is true.</returns>
    public bool AllowsOrUnassigned(Guid? projectId) => projectId is null || Allows(projectId.Value);
}
