// File: ProjectListContracts.cs
// build-console-polish: the wire shape of one row of GET /api/v1/projects. It is the existing ProjectSummary shape (same property
// names, so current consumers are unaffected) plus four additive fields the project list screen shows.

using AgentPlatform.ProjectsService.Application.Models;
using AgentPlatform.WebApiGateway.Application.Interfaces;

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>One project of the list with its counts.</summary>
/// <param name="ProjectId">The project's identity.</param>
/// <param name="TenantId">The owning tenant (always the caller's).</param>
/// <param name="Name">Display name.</param>
/// <param name="Description">Optional description.</param>
/// <param name="StatusCode">"Active" or "Archived" (unchanged field).</param>
/// <param name="CreatedBy">The creating user's id.</param>
/// <param name="CreatedAt">When the project was created.</param>
/// <param name="Status">The same value as <paramref name="StatusCode"/> ("Active" or "Archived"), under the name the list screen uses.</param>
/// <param name="WorkflowCount">Workflows of the project that are not deleted.</param>
/// <param name="MemberCount">Members of the project.</param>
/// <param name="Runs7d">Runs of the project's workflows started in the last seven days.</param>
public sealed record ProjectListItemHttpResponse(
    Guid ProjectId,
    Guid TenantId,
    string Name,
    string? Description,
    string StatusCode,
    Guid CreatedBy,
    DateTimeOffset CreatedAt,
    string Status,
    int WorkflowCount,
    int MemberCount,
    int Runs7d)
{
    /// <summary>Combines a project row with its counts (zeros when it has none).</summary>
    /// <param name="project">The project row.</param>
    /// <param name="stats">The tenant's per-project counts, keyed by project id.</param>
    /// <returns>The wire row.</returns>
    public static ProjectListItemHttpResponse From(ProjectSummary project, IReadOnlyDictionary<Guid, ProjectStats> stats)
    {
        var s = stats.TryGetValue(project.ProjectId, out var found) ? found : new ProjectStats(0, 0, 0);
        return new ProjectListItemHttpResponse(
            project.ProjectId, project.TenantId, project.Name, project.Description, project.StatusCode, project.CreatedBy, project.CreatedAt,
            project.StatusCode, s.WorkflowCount, s.MemberCount, s.RunsLast7Days);
    }
}
