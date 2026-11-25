// File: IProjectStatsReader.cs
// build-console-polish: a narrow read port next to IProjectScopeReader. The Console's project list shows, for every project, how
// many workflows it holds, how many members it has and how many runs were created in the last seven days. The workflow count
// belongs to the registry schema and the run count to the execution schema, so the numbers are read here (the Gateway already
// owns cross-schema reads) rather than through the Projects service, and in ONE set-based round trip per request: never one
// call per project.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>The counts shown beside one project in the project list.</summary>
/// <param name="WorkflowCount">Workflows of the project that are not deleted.</param>
/// <param name="MemberCount">Members of the project.</param>
/// <param name="RunsLast7Days">Runs of the project's workflows started in the window.</param>
public sealed record ProjectStats(int WorkflowCount, int MemberCount, int RunsLast7Days);

/// <summary>Reads per-project counts for a tenant, set-based.</summary>
public interface IProjectStatsReader
{
    /// <summary>Counts workflows, members and recent runs for every project of the tenant that has any.</summary>
    /// <param name="tenantId">The caller's validated tenant; only that tenant's rows are counted.</param>
    /// <param name="runsSinceUtc">Runs started at or after this instant count towards the run total.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Project id to counts; a project with nothing to count is absent (callers treat that as zeros).</returns>
    Task<IReadOnlyDictionary<Guid, ProjectStats>> GetForTenantAsync(Guid tenantId, DateTime runsSinceUtc, CancellationToken cancellationToken = default);
}
