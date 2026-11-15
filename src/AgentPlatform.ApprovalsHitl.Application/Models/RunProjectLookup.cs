// File: RunProjectLookup.cs
// The three-way outcome of resolving a run's project for an explicit tenant. A lookup failure (run, version or
// definition not found in the tenant) is NOT the same as "this workflow has no project": the first must fail
// closed (notify nobody), the second keeps tenant-wide behaviour.

namespace AgentPlatform.ApprovalsHitl.Application.Models;

/// <summary>What kind of answer a run-project lookup produced.</summary>
public enum RunProjectLookupKind
{
    /// <summary>The run/version/definition chain did not resolve inside the tenant. Fail closed.</summary>
    NotFound = 0,

    /// <summary>The chain resolved and the workflow has no project (tenant-wide).</summary>
    NoProject = 1,

    /// <summary>The chain resolved and the workflow belongs to a project.</summary>
    Project = 2,
}

/// <summary>The result of <c>GetProjectIdForTenantAsync</c>.</summary>
/// <param name="Kind">Which of the three outcomes this is.</param>
/// <param name="ProjectId">The project id, set only when <paramref name="Kind"/> is <see cref="RunProjectLookupKind.Project"/>.</param>
public sealed record RunProjectLookup(RunProjectLookupKind Kind, Guid? ProjectId = null)
{
    /// <summary>The lookup failed: nothing resolved in the tenant.</summary>
    public static RunProjectLookup NotFound { get; } = new(RunProjectLookupKind.NotFound);

    /// <summary>The workflow resolved but has no project.</summary>
    public static RunProjectLookup NoProject { get; } = new(RunProjectLookupKind.NoProject);

    /// <summary>Creates the Project outcome.</summary>
    /// <param name="projectId">The workflow's project.</param>
    /// <returns>A Project result.</returns>
    public static RunProjectLookup InProject(Guid projectId) => new(RunProjectLookupKind.Project, projectId);
}
