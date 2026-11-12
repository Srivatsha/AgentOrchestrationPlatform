// File: IRunAttributionReader.cs
// Looks up, for a run, the two facts every LLM call of that run is attributed to: the run's project (the
// project of its workflow) and the user who started it. Both come from the platform's own rows
// (execution.RunHistory, registry.WorkflowVersions, registry.WorkflowDefinitions), never from anything the
// workflow or a client supplies. Called from activity-side code only (the LLM client adapter inside a
// node-execution activity), never from replayed orchestration code.
//
// Sub-workflow runs share the root run's RunId (the orchestration passes ParentRunId as the child's RunId), so
// a child's LLM calls resolve to the root run's row: the same starter and the root workflow's project.

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>The project and starting user a run's LLM usage is attributed to.</summary>
/// <param name="ProjectId">The project of the run's workflow, or null when the workflow has none or the run is unknown.</param>
/// <param name="UserId">The user who started the run, or null for a trigger-started run or an unknown run.</param>
public sealed record RunAttribution(Guid? ProjectId, Guid? UserId)
{
    /// <summary>No attribution (unknown run).</summary>
    public static readonly RunAttribution None = new(null, null);
}

/// <summary>Reads a run's attribution by run id and tenant.</summary>
public interface IRunAttributionReader
{
    /// <summary>Reads a run's attribution.</summary>
    /// <param name="tenantId">The run's tenant (a run of another tenant is "unknown": no attribution).</param>
    /// <param name="runId">The run.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The attribution, cached per run.</returns>
    Task<RunAttribution> GetAsync(Guid tenantId, Guid runId, CancellationToken ct);
}
