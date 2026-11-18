// File: ProjectNameResolver.cs
// Resolves display names for the projects a Registry response mentions (build-workflow-names-per-project).
// Workflow names are unique per project, so a workflow list that spans projects shows the project next to
// the name. The name comes from IProjectReader (the one accepted way to read a project; tenant-filtered by
// the ambient tenant) and is released only for a project the caller's access scope allows, so a response can
// never carry the name of a project the caller cannot reach (the scope comes from IProjectAccessPolicy, the
// single membership seam; no second membership check lives here).

namespace AgentPlatform.WorkflowRegistry.Api.Endpoints;

using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Models;

/// <summary>Looks up project display names for a set of project ids, restricted to what the caller may reach.</summary>
internal static class ProjectNameResolver
{
    /// <summary>Resolves the names of the distinct, reachable projects among <paramref name="projectIds"/>.</summary>
    /// <param name="reader">The project reader (ambient-tenant filtered).</param>
    /// <param name="scope">The caller's access scope from the single policy.</param>
    /// <param name="projectIds">The project ids a response mentions; nulls are ignored.</param>
    /// <returns>A map from project id to name; a project the caller cannot reach, or that does not exist, is absent.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Take the distinct non-null ids and drop any the scope does not allow (never even queried).
    /// 2. Read each remaining project through IProjectReader (a miss, or another tenant's id, returns null and is skipped).
    /// 3. Return id to name.
    /// </remarks>
    public static async Task<IReadOnlyDictionary<Guid, string>> ResolveAsync(
        IProjectReader reader, ProjectAccessScope scope, IEnumerable<Guid?> projectIds)
    {
        var names = new Dictionary<Guid, string>();
        foreach (var id in projectIds.Where(p => p.HasValue).Select(p => p!.Value).Distinct())
        {
            if (!scope.Allows(id))
            {
                continue;
            }

            var project = await reader.FindAsync(id).ConfigureAwait(false);
            if (project is not null)
            {
                names[id] = project.Name;
            }
        }

        return names;
    }

    /// <summary>Looks up one project's name from a resolved map.</summary>
    /// <param name="names">The map from <see cref="ResolveAsync"/>.</param>
    /// <param name="projectId">The project id, or null for "no project".</param>
    /// <returns>The name, or null when there is no project or the name was not released.</returns>
    public static string? NameOf(IReadOnlyDictionary<Guid, string> names, Guid? projectId) =>
        projectId is { } id && names.TryGetValue(id, out var name) ? name : null;
}
