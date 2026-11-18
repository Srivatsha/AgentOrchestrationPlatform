// File: ApprovalProjectScope.cs
// Which projects a caller may see approval tasks for: every project (a tenant Admin) or an explicit set
// (the projects the caller is a member of). A task whose workflow has no project is always allowed
// (today's behaviour for unassigned workflows). Built only by IApprovalProjectAccess from the validated
// token's tenant and user, never from a request value.

namespace AgentPlatform.ApprovalsHitl.Application.Models;

/// <summary>The set of projects whose approval tasks a caller may see.</summary>
public sealed class ApprovalProjectScope
{
    private readonly HashSet<Guid> _ids;

    /// <summary>Builds a scope; reachable only through the static factories.</summary>
    /// <param name="unrestricted">True when every project is allowed.</param>
    /// <param name="ids">The allowed project ids (ignored when unrestricted).</param>
    private ApprovalProjectScope(bool unrestricted, IEnumerable<Guid> ids)
    {
        Unrestricted = unrestricted;
        _ids = new HashSet<Guid>(ids);
    }

    /// <summary>True when every project is allowed (a tenant Admin).</summary>
    public bool Unrestricted { get; }

    /// <summary>The allowed project ids when not unrestricted.</summary>
    public IReadOnlyCollection<Guid> ProjectIds => _ids;

    /// <summary>Creates the unrestricted scope.</summary>
    /// <returns>A scope allowing every project.</returns>
    public static ApprovalProjectScope All() => new(true, Array.Empty<Guid>());

    /// <summary>Creates a scope limited to the given projects.</summary>
    /// <param name="projectIds">The allowed project ids.</param>
    /// <returns>A scope allowing only those projects.</returns>
    public static ApprovalProjectScope Only(IEnumerable<Guid> projectIds) => new(false, projectIds);

    /// <summary>Whether a task in the given project (null = workflow has no project) may be seen.</summary>
    /// <param name="projectId">The task's workflow's project, or null.</param>
    /// <returns>True when allowed.</returns>
    public bool AllowsOrUnassigned(Guid? projectId) => projectId is null || Unrestricted || _ids.Contains(projectId.Value);
}
